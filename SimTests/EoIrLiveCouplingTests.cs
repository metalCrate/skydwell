using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using SimCli;
using SimCore;
using SimCore.Contracts;
using Xunit;

namespace SimTests;

// MilSim Track B1 (B1_6): EO/IR live coupling. A dual-regime airframe with a ThermalSource template
// emits from the engine's actual post-lag power fractions; the authored afterburner flag is ignored
// on that path. Legacy airframes keep the untouched authored AfterburnerOn/ThrottleLin path.
public sealed class EoIrLiveCouplingTests
{
    private const double Dt = 1.0 / 120;
    private const double Degree = Math.PI / 180;
    private static readonly Vec3d AircraftPos = new(0, 0, 5000);
    private static readonly Vec3d Astern = new(-200, 0, 5000);

    // Rear-quarter observer: 30 degrees off the tail axis, clear of the fuselage occlusion capsule.
    private static readonly Vec3d Quarter =
        new(-200 * Math.Cos(30 * Degree), 200 * Math.Sin(30 * Degree), 5000);

    // ---------------------------------------------------------------------------------------------
    // Direct ThermalSignatureModel tests.
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void EngineDrivenNozzleTemperatureFollowsActualFractionsAtEndpointsAndTransients()
    {
        ThermalSourceProfile template = BaseProfile();
        (double Dry, double Ab)[] cases = [(0.0, 0.0), (1.0, 0.0), (1.0, 1.0), (0.5, 0.4), (0.25, 0.75), (0.8, 0.1)];
        var nozzleMwir = new double[cases.Length];
        for (int index = 0; index < cases.Length; index++)
        {
            (double dry, double ab) = cases[index];
            // Authored afterburner is on and the authored throttle is high: neither may influence the result.
            ThermalSourceProfile profile = EngineProfile(template, dry, ab, authoredAfterburner: true, throttle: 0.9);
            RadiantPrimitive nozzle = AssertNozzleBands(profile, Astern, dry, ab);
            nozzleMwir[index] = nozzle.GetIntensityWsr(SpectralBand.MwirCont);
        }

        // Endpoints reproduce the calibrated idle/military/afterburner nozzle temperatures. In MWIR the
        // greybody nozzle rises with temperature: idle 450 K < (0.8, 0.1)=594 K < MIL 600 K <
        // (0.5, 0.4)=621 K < (0.25, 0.75)=667.5 K < full AB 840 K.
        Assert.True(nozzleMwir[0] < nozzleMwir[5] && nozzleMwir[5] < nozzleMwir[1]);
        Assert.True(nozzleMwir[1] < nozzleMwir[3] && nozzleMwir[3] < nozzleMwir[4] && nozzleMwir[4] < nozzleMwir[2]);
        Assert.Equal(Temperature(template, 0.0, 0.0), template.NozzleIdleTemperatureK, 12);
        Assert.Equal(Temperature(template, 1.0, 0.0), template.NozzleMilTemperatureK, 12);
        Assert.Equal(Temperature(template, 1.0, 1.0), template.NozzleAfterburnerTemperatureK, 12);

        // The engine-driven endpoints match the legacy idle/MIL/AB nozzle temperatures.
        AssertNozzleBands(template with { EnginePowerDriven = false, AfterburnerOn = false, ThrottleLin = 0.0 }, Astern, 0.0, 0.0);
        AssertNozzleBands(template with { EnginePowerDriven = false, AfterburnerOn = false, ThrottleLin = 1.0 }, Astern, 1.0, 0.0);
        AssertNozzleBands(template with { EnginePowerDriven = false, AfterburnerOn = true, ThrottleLin = 0.0 }, Astern, 1.0, 1.0);
    }

    [Fact]
    public void EngineDrivenPlumeReproducesIdleMilFullAbAndNestedBlendEndpoints()
    {
        ThermalSourceProfile template = PlumeOnly(BaseProfile());
        double scale = 0.35; // tail aspect, sea-level pressure, no occlusion

        // Idle: 25% of the military reference, not zero and not the afterburner reference.
        RadiantPrimitive idle = AssertPlumeBands(EngineProfile(template, 0.0, 0.0), Astern, 0.0, 0.0);
        Assert.Equal(0.25 * template.PlumeSwirMilWsr * scale, idle.GetIntensityWsr(SpectralBand.Swir), 9);
        Assert.Equal(0.25 * template.PlumeMwirContMilWsr * scale, idle.GetIntensityWsr(SpectralBand.MwirCont), 9);
        Assert.Equal(0.25 * template.PlumeMwirPlumeMilWsr * scale, idle.GetIntensityWsr(SpectralBand.MwirPlume), 9);

        // Military: exactly the military references at full scale.
        RadiantPrimitive military = AssertPlumeBands(EngineProfile(template, 1.0, 0.0), Astern, 1.0, 0.0);
        Assert.Equal(template.PlumeSwirMilWsr * scale, military.GetIntensityWsr(SpectralBand.Swir), 9);
        Assert.Equal(template.PlumeMwirContMilWsr * scale, military.GetIntensityWsr(SpectralBand.MwirCont), 9);
        Assert.Equal(template.PlumeMwirPlumeMilWsr * scale, military.GetIntensityWsr(SpectralBand.MwirPlume), 9);

        // Full afterburner: exactly the afterburner references. SWIR drops because the calibrated
        // 2777 -> 743 W/sr delta is negative; MWIR rises strongly.
        RadiantPrimitive afterburner = AssertPlumeBands(EngineProfile(template, 1.0, 1.0), Astern, 1.0, 1.0);
        Assert.Equal(template.PlumeSwirAfterburnerWsr * scale, afterburner.GetIntensityWsr(SpectralBand.Swir), 9);
        Assert.Equal(template.PlumeMwirContAfterburnerWsr * scale, afterburner.GetIntensityWsr(SpectralBand.MwirCont), 9);
        Assert.Equal(template.PlumeMwirPlumeAfterburnerWsr * scale, afterburner.GetIntensityWsr(SpectralBand.MwirPlume), 9);
        Assert.True(afterburner.GetIntensityWsr(SpectralBand.Swir) < military.GetIntensityWsr(SpectralBand.Swir));
        Assert.True(afterburner.GetIntensityWsr(SpectralBand.MwirCont) > military.GetIntensityWsr(SpectralBand.MwirCont));
        Assert.True(afterburner.GetIntensityWsr(SpectralBand.MwirPlume) > military.GetIntensityWsr(SpectralBand.MwirPlume));

        // Partial fractions follow the nested blend, including the afterburner reference below the
        // military one in SWIR while the other bands rise.
        foreach ((double dry, double ab) in new[] { (0.5, 0.4), (0.25, 0.75), (0.8, 0.1), (0.3, 0.9), (0.6, 0.2) })
        {
            RadiantPrimitive blended = AssertPlumeBands(EngineProfile(template, dry, ab), Astern, dry, ab);
            if (ab > 0.0)
            {
                Assert.True(blended.GetIntensityWsr(SpectralBand.MwirPlume) > military.GetIntensityWsr(SpectralBand.MwirPlume));
            }
        }

        // Pressure and aspect are a separate common scale: rear-quarter at 30 degrees, 30 kPa ambient.
        ThermalSourceProfile quarterTemplate = template with { AmbientPressurePa = 30_000.0 };
        RadiantPrimitive quarter = AssertPlumeBands(EngineProfile(quarterTemplate, 0.5, 0.4), Quarter, 0.5, 0.4);
        double pressureScale = Math.Pow(30_000.0 / 101_325.0, 0.32);
        double aspectScale = 0.35 + (0.65 * Math.Sin(30 * Degree));
        double milWeight = (1.0 - 0.4) * (0.25 + (0.75 * 0.5));
        Assert.Equal(((milWeight * 2777.0) + (0.4 * 743.0)) * pressureScale * aspectScale,
            quarter.GetIntensityWsr(SpectralBand.Swir), 9);
        Assert.True(quarter.GetIntensityWsr(SpectralBand.MwirPlume) > 0.0);
    }

    [Fact]
    public void EngineDrivenPlumeBandsStayNonnegativeAndAboveTheIdleFloorAcrossTheFractionGrid()
    {
        ThermalSourceProfile template = PlumeOnly(BaseProfile());
        double scale = 0.35;
        double floorSwir = 0.25 * template.PlumeSwirMilWsr * scale;

        // Dry sweep with no afterburner: the 25% idle floor is preserved and the military reference
        // rises monotonically to full MIL; the afterburner reference never contributes.
        double previous = double.NegativeInfinity;
        for (int step = 0; step <= 20; step++)
        {
            double dry = step / 20.0;
            RadiantPrimitive plume = AssertPlumeBands(EngineProfile(template, dry, 0.0), Astern, dry, 0.0);
            double swir = plume.GetIntensityWsr(SpectralBand.Swir);
            Assert.True(swir >= floorSwir - 1e-9, $"dry {dry}: SWIR {swir:R} below the idle floor {floorSwir:R}.");
            Assert.True(swir <= (template.PlumeSwirMilWsr * scale) + 1e-9, $"dry {dry}: SWIR {swir:R} above the military reference.");
            Assert.True(swir >= previous - 1e-12, $"dry {dry}: SWIR is not monotonic in the dry fraction.");
            previous = swir;
        }

        Assert.Equal(template.PlumeSwirMilWsr * scale, previous, 9);

        // Full fraction grid: every band is finite and nonnegative, including the negative SWIR delta.
        foreach (double dry in new[] { 0.0, 0.1, 0.25, 0.4, 0.5, 0.6, 0.75, 0.9, 1.0 })
        {
            foreach (double ab in new[] { 0.0, 0.05, 0.1, 0.25, 0.4, 0.5, 0.6, 0.75, 0.9, 0.95, 1.0 })
            {
                RadiantPrimitive plume = AssertPlumeBands(EngineProfile(template, dry, ab), Astern, dry, ab);
                foreach (SpectralBand band in new[]
                         { SpectralBand.Uvc, SpectralBand.NearUv, SpectralBand.Swir, SpectralBand.MwirCont, SpectralBand.MwirPlume, SpectralBand.Lwir })
                {
                    double value = plume.GetIntensityWsr(band);
                    Assert.True(double.IsFinite(value) && value >= 0.0, $"dry {dry}, ab {ab}: {band} = {value:R}.");
                }
            }
        }

        // With the dry fraction pinned at 1, raising the afterburner fraction lowers SWIR monotonically
        // from the military reference (2777) to the afterburner reference (743) and never undershoots it.
        double last = double.PositiveInfinity;
        for (int step = 0; step <= 20; step++)
        {
            double ab = step / 20.0;
            RadiantPrimitive plume = AssertPlumeBands(EngineProfile(template, 1.0, ab), Astern, 1.0, ab);
            double swir = plume.GetIntensityWsr(SpectralBand.Swir);
            Assert.True(swir >= (template.PlumeSwirAfterburnerWsr * scale) - 1e-9);
            Assert.True(swir <= last + 1e-12);
            last = swir;
        }

        Assert.Equal(template.PlumeSwirAfterburnerWsr * scale, last, 9);
    }

    [Fact]
    public void ZeroAbFractionLeavesMilitaryPlumeNozzleAndMachSkinHeatingIntact()
    {
        ThermalSourceProfile template = BaseProfile(); // full default components, Mach 1.5, 250 K ambient
        double skinTemperature = ThermalSignatureModel.ComputeSkinTemperatureK(template.AmbientTemperatureK, template.Mach,
            template.SkinRecoveryFactor);
        double skinArea = ThermalSignatureModel.EvaluateSkinProjectedAreaM2(template, 0.0);
        RadiantPrimitive fullAbPlume = Plume(Evaluate(PlumeOnly(EngineProfile(template, 1.0, 1.0)), Astern));

        foreach (double dry in new[] { 0.0, 0.35, 0.6, 1.0 })
        {
            ThermalSourceProfile profile = EngineProfile(template, dry, 0.0, authoredAfterburner: true, throttle: 0.9);
            RadiantPrimitive[] primitives = Evaluate(profile, Astern);
            // Nozzle, plume and skin all remain; the intake face is not visible from astern.
            Assert.Equal(3, primitives.Length);
            RadiantPrimitive plume = AssertPlumeBands(profile, Astern, dry, 0.0);
            RadiantPrimitive nozzle = AssertNozzleBands(profile, Astern, dry, 0.0);
            RadiantPrimitive skin = Skin(primitives);

            // Military plume at its nested weight: never above the military reference, never the AB one.
            double milWeight = 0.25 + (0.75 * dry);
            Assert.True(plume.GetIntensityWsr(SpectralBand.Swir) > 0.0);
            Assert.Equal(milWeight * template.PlumeSwirMilWsr * 0.35, plume.GetIntensityWsr(SpectralBand.Swir), 9);
            Assert.True(plume.GetIntensityWsr(SpectralBand.Swir) <= (template.PlumeSwirMilWsr * 0.35) + 1e-9);
            Assert.True(plume.GetIntensityWsr(SpectralBand.MwirPlume) < fullAbPlume.GetIntensityWsr(SpectralBand.MwirPlume));
            Assert.True(nozzle.GetIntensityWsr(SpectralBand.MwirCont) > 0.0);
            Assert.Equal(Temperature(template, dry, 0.0), 450.0 + (dry * 150.0), 12);

            // Mach skin heating is present and depends only on ambient/Mach: identical at idle and full AB.
            Assert.True(skin.GetIntensityWsr(SpectralBand.MwirCont) > 0.0);
            Assert.True(skin.GetIntensityWsr(SpectralBand.Swir) > 0.0);
            RadiantPrimitive idleSkin = Skin(Evaluate(EngineProfile(template, 0.0, 0.0), Astern));
            RadiantPrimitive abSkin = Skin(Evaluate(EngineProfile(template, 1.0, 1.0), Astern));
            foreach (SpectralBand band in new[] { SpectralBand.Swir, SpectralBand.MwirCont, SpectralBand.Lwir })
            {
                Assert.Equal(idleSkin.GetIntensityWsr(band), skin.GetIntensityWsr(band));
                Assert.Equal(abSkin.GetIntensityWsr(band), skin.GetIntensityWsr(band));
                Assert.Equal(ThermalSignatureModel.GraybodyBandIntensityWsr(template.SkinEmissivity, skinArea, band, skinTemperature),
                    skin.GetIntensityWsr(band), 9);
            }
        }

        // At the same dry fraction with AB zero, the engine-driven path equals the legacy dry mapping.
        ThermalSourceProfile legacyDry = template with { EnginePowerDriven = false, AfterburnerOn = false, ThrottleLin = 0.6 };
        ThermalSourceProfile engineDry = EngineProfile(template, 0.6, 0.0);
        ComparePrimitives(Evaluate(legacyDry, Astern), Evaluate(engineDry, Astern), 1e-9);
    }

    [Fact]
    public void EngineOutCoolsNozzleAndRemovesPlumeWhileSkinHeatingRemains()
    {
        ThermalSourceProfile template = BaseProfile();
        ThermalSourceProfile hot = EngineProfile(template, 1.0, 0.75, authoredAfterburner: true, throttle: 1.0);
        ThermalSourceProfile cold = hot with { EngineNoFuel = true };
        RadiantPrimitive[] hotPrimitives = Evaluate(hot, Astern);
        RadiantPrimitive[] coldPrimitives = Evaluate(cold, Astern);
        // Fueled: nozzle, plume and skin. Engine-out: ambient-temperature nozzle and Mach-heated
        // skin only; the intake face is not visible from astern, and no plume primitive is emitted.
        Assert.Equal(3, hotPrimitives.Length);
        Assert.Equal(2, coldPrimitives.Length);
        Assert.Single(hotPrimitives, p => !p.IsOpaqueSolid);
        Assert.DoesNotContain(coldPrimitives, p => !p.IsOpaqueSolid);

        RadiantPrimitive hotNozzle = Nozzle(hotPrimitives);
        RadiantPrimitive coldNozzle = Nozzle(coldPrimitives);
        double nozzleArea = ThermalSignatureModel.EvaluateNozzleCavityAreaM2(cold, Astern);
        foreach (SpectralBand band in new[] { SpectralBand.Swir, SpectralBand.MwirCont, SpectralBand.Lwir })
        {
            AssertBand(coldNozzle, band,
                ThermalSignatureModel.GraybodyBandIntensityWsr(template.NozzleEmissivity, nozzleArea, band, cold.AmbientTemperatureK));
        }
        Assert.True(coldNozzle.GetIntensityWsr(SpectralBand.MwirCont) < hotNozzle.GetIntensityWsr(SpectralBand.MwirCont));
        Assert.True(coldNozzle.GetIntensityWsr(SpectralBand.Swir) < hotNozzle.GetIntensityWsr(SpectralBand.Swir));

        // The pattern of optical skin heating does not care whether fuel is present.
        RadiantPrimitive hotSkin = Skin(hotPrimitives);
        RadiantPrimitive coldSkin = Skin(coldPrimitives);
        foreach (SpectralBand band in new[] { SpectralBand.Swir, SpectralBand.MwirCont, SpectralBand.Lwir })
        {
            Assert.Equal(hotSkin.GetIntensityWsr(band), coldSkin.GetIntensityWsr(band), 12);
        }
        Assert.True(coldSkin.GetIntensityWsr(SpectralBand.MwirCont) > 0.0);
        Assert.True(coldSkin.GetIntensityWsr(SpectralBand.Swir) > 0.0);

        // A plume-only engine-out profile emits nothing at all.
        Assert.Empty(Evaluate(PlumeOnly(cold), Astern));
        // Engine-out is a runtime state of an engine-driven profile, not a legacy opt-in.
        Assert.Throws<ArgumentOutOfRangeException>(() => Evaluate(template with { EngineNoFuel = true }, Astern));
        // The same invariant applies to rocket profiles before their early validation return.
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            ThermalSignatureModel.ValidateProfile(ThermalSourceProfile.DefaultRocketMotor with { EngineNoFuel = true }));

        // The disclosed intake caveat is locked in: viewed from ahead, the straight-duct intake
        // compressor face is identical with or without fuel while nozzle/plume are not.
        var ahead = new Vec3d(200, 0, 5000);
        double noseX = AircraftPos.X + (template.LengthM * 0.5);
        RadiantPrimitive hotIntake = FindOpaque(Evaluate(hot, ahead), noseX);
        RadiantPrimitive coldIntake = FindOpaque(Evaluate(cold, ahead), noseX);
        foreach (SpectralBand band in new[] { SpectralBand.Swir, SpectralBand.MwirCont, SpectralBand.MwirPlume, SpectralBand.Lwir })
        {
            Assert.Equal(hotIntake.GetIntensityWsr(band), coldIntake.GetIntensityWsr(band), 12);
        }
        Assert.True(coldIntake.GetIntensityWsr(SpectralBand.MwirCont) > 0.0);
        Assert.True(coldIntake.GetIntensityWsr(SpectralBand.Lwir) > 0.0);
    }

    [Fact]
    public void AuthoredAfterburnerAndThrottleAreIgnoredOnTheEngineDrivenPath()
    {
        ThermalSourceProfile template = BaseProfile();
        foreach ((double dry, double ab) in new[] { (0.0, 0.0), (1.0, 0.0), (0.5, 0.4), (1.0, 1.0), (0.2, 0.9) })
        {
            // Same actual fractions, opposite authored flag and throttle: bit-identical primitives.
            ThermalSourceProfile hostile = EngineProfile(template, dry, ab, authoredAfterburner: true, throttle: 0.95);
            ThermalSourceProfile benign = EngineProfile(template, dry, ab, authoredAfterburner: false, throttle: 0.0);
            RadiantPrimitive[] withHostile = Evaluate(hostile, Astern);
            RadiantPrimitive[] withBenign = Evaluate(benign, Astern);
            Assert.Equal(withBenign.Length, withHostile.Length);
            for (int index = 0; index < withHostile.Length; index++)
            {
                Assert.Equal(withBenign[index].IsOpaqueSolid, withHostile[index].IsOpaqueSolid);
                Assert.Equal(withBenign[index].PositionM.X, withHostile[index].PositionM.X);
                Assert.Equal(withBenign[index].ProjectedAreaM2, withHostile[index].ProjectedAreaM2);
                foreach (SpectralBand band in new[]
                         { SpectralBand.Uvc, SpectralBand.NearUv, SpectralBand.Swir, SpectralBand.MwirCont, SpectralBand.MwirPlume, SpectralBand.Lwir })
                {
                    Assert.Equal(withBenign[index].GetIntensityWsr(band), withHostile[index].GetIntensityWsr(band));
                }
            }
        }

        // Idle fractions with authored afterburner on are idle: SWIR sits on the 25% military floor
        // (0.25 * 2777), not on the full-scale afterburner reference (743) and not at zero.
        RadiantPrimitive idle = AssertPlumeBands(PlumeOnly(EngineProfile(template, 0.0, 0.0, authoredAfterburner: true, throttle: 1.0)),
            Astern, 0.0, 0.0);
        Assert.Equal(0.25 * 2777.0 * 0.35, idle.GetIntensityWsr(SpectralBand.Swir), 9);
        Assert.True(idle.GetIntensityWsr(SpectralBand.Swir) > 0.25 * 743.0 * 0.35);
        Assert.True(idle.GetIntensityWsr(SpectralBand.Swir) < 2777.0 * 0.35);

        // Military fractions with authored afterburner on stay on the 600 K military nozzle, not 840 K.
        RadiantPrimitive milNozzle = AssertNozzleBands(EngineProfile(template, 1.0, 0.0, authoredAfterburner: true, throttle: 1.0), Astern, 1.0, 0.0);
        RadiantPrimitive abNozzle = AssertNozzleBands(EngineProfile(template, 1.0, 1.0, authoredAfterburner: false, throttle: 0.0), Astern, 1.0, 1.0);
        Assert.True(milNozzle.GetIntensityWsr(SpectralBand.MwirCont) < abNozzle.GetIntensityWsr(SpectralBand.MwirCont));
    }

    [Fact]
    public void LegacyProfilesKeepTheAuthoredAfterburnerAndThrottlePath()
    {
        ThermalSourceProfile template = BaseProfile();
        double scale = 0.35;

        // Legacy afterburner: AfterburnerOn=true overrides the throttle for nozzle and plume.
        ThermalSourceProfile legacyAb = template with { EnginePowerDriven = false, AfterburnerOn = true, ThrottleLin = 0.2 };
        RadiantPrimitive[] abPrimitives = Evaluate(legacyAb, Astern);
        Assert.Equal(3, abPrimitives.Length);
        RadiantPrimitive abPlume = Plume(abPrimitives);
        AssertBand(abPlume, SpectralBand.Swir, template.PlumeSwirAfterburnerWsr * scale);
        AssertBand(abPlume, SpectralBand.MwirCont, template.PlumeMwirContAfterburnerWsr * scale);
        AssertBand(abPlume, SpectralBand.MwirPlume, template.PlumeMwirPlumeAfterburnerWsr * scale);
        double abArea = ThermalSignatureModel.EvaluateNozzleCavityAreaM2(legacyAb, Astern);
        AssertBand(Nozzle(abPrimitives), SpectralBand.MwirCont,
            ThermalSignatureModel.GraybodyBandIntensityWsr(template.NozzleEmissivity, abArea, SpectralBand.MwirCont,
                template.NozzleAfterburnerTemperatureK));

        // Legacy dry: nozzle temperature and the plume's linear throttle weight follow ThrottleLin.
        ThermalSourceProfile legacyDry = template with { EnginePowerDriven = false, AfterburnerOn = false, ThrottleLin = 0.6 };
        RadiantPrimitive[] dryPrimitives = Evaluate(legacyDry, Astern);
        double throttleScale = 0.25 + (0.75 * 0.6);
        RadiantPrimitive dryPlume = Plume(dryPrimitives);
        AssertBand(dryPlume, SpectralBand.Swir, template.PlumeSwirMilWsr * scale * throttleScale);
        AssertBand(dryPlume, SpectralBand.MwirCont, template.PlumeMwirContMilWsr * scale * throttleScale);
        AssertBand(dryPlume, SpectralBand.MwirPlume, template.PlumeMwirPlumeMilWsr * scale * throttleScale);
        double dryArea = ThermalSignatureModel.EvaluateNozzleCavityAreaM2(legacyDry, Astern);
        double dryNozzleTemperature = template.NozzleIdleTemperatureK +
            ((template.NozzleMilTemperatureK - template.NozzleIdleTemperatureK) * 0.6);
        AssertBand(Nozzle(dryPrimitives), SpectralBand.MwirCont,
            ThermalSignatureModel.GraybodyBandIntensityWsr(template.NozzleEmissivity, dryArea, SpectralBand.MwirCont, dryNozzleTemperature));

        // Legacy idle: 25% military plume floor and the idle nozzle temperature.
        ThermalSourceProfile legacyIdle = template with { EnginePowerDriven = false, AfterburnerOn = false, ThrottleLin = 0.0 };
        RadiantPrimitive[] idlePrimitives = Evaluate(legacyIdle, Astern);
        AssertBand(Plume(idlePrimitives), SpectralBand.Swir, template.PlumeSwirMilWsr * scale * 0.25);
        AssertBand(Nozzle(idlePrimitives), SpectralBand.MwirCont,
            ThermalSignatureModel.GraybodyBandIntensityWsr(template.NozzleEmissivity,
                ThermalSignatureModel.EvaluateNozzleCavityAreaM2(legacyIdle, Astern), SpectralBand.MwirCont,
                template.NozzleIdleTemperatureK));

        // The engine-driven military endpoint equals the legacy dry mapping at the same fraction; the
        // legacy AB and legacy dry outputs are clearly different from each other.
        ComparePrimitives(dryPrimitives, Evaluate(EngineProfile(template, 0.6, 0.0), Astern), 1e-9);
        Assert.True(abPlume.GetIntensityWsr(SpectralBand.Swir) < dryPlume.GetIntensityWsr(SpectralBand.Swir));
        Assert.True(abPlume.GetIntensityWsr(SpectralBand.MwirPlume) > dryPlume.GetIntensityWsr(SpectralBand.MwirPlume));
    }

    [Theory]
    [InlineData(-0.01, 0.0)]
    [InlineData(1.01, 0.0)]
    [InlineData(0.0, -0.01)]
    [InlineData(0.0, 1.01)]
    [InlineData(double.NaN, 0.0)]
    [InlineData(0.0, double.NaN)]
    [InlineData(double.PositiveInfinity, 0.0)]
    [InlineData(0.0, double.NegativeInfinity)]
    public void EngineDrivenFractionsMustBeFiniteAndWithinTheUnitInterval(double dry, double ab)
    {
        ThermalSourceProfile driven = EngineProfile(BaseProfile(), dry, ab);
        Assert.Throws<ArgumentOutOfRangeException>(() => ThermalSignatureModel.ValidateProfile(in driven));
        Assert.Throws<ArgumentOutOfRangeException>(() => Evaluate(driven, Astern));

        // Legacy profiles ignore the runtime engine fields entirely.
        ThermalSourceProfile legacy = BaseProfile() with
        {
            EnginePowerDriven = false,
            EngineDryPowerFrac = dry,
            EngineAbPowerFrac = ab,
        };
        ThermalSignatureModel.ValidateProfile(in legacy);
        Assert.Equal(3, Evaluate(legacy, Astern).Length);
    }

    // ---------------------------------------------------------------------------------------------
    // World EO/IR scene tests through SimWorld.BuildRadiantScene.
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void WorldRadiantSceneUsesPostLagActualFractionsNotCommandTargets()
    {
        SimDefSet assets = DualAssets();
        AirframeDefinition definition = assets.Airframes["dual.simdef"];
        IAtmosphereService atmosphere = assets.Atmospheres["air.simdef"];
        FlightState initial = State(new Vec3d(80, 0, 0), 5000);
        SimWorld world = SimWorld.CreateMultiBody(Dt, 37UL, 8, 32, assets.ConfigSetHash);
        EntityHandle aircraft = world.SpawnAirframe(assets, "dual.simdef", "air.simdef", null, in initial);
        world.SetEoIrSunDirectionWorld(new Vec3d(0, 0, -1));
        var dryCommand = new PlayerInput { ThrottleLin = 0.4 };
        var fullCommand = new PlayerInput { ThrottleLin = 1.0 };
        world.SetAirframeInput(aircraft, dryCommand);
        SimWorld.AdvanceSteps(ref world, default, 20, Dt);
        world.SetAirframeInput(aircraft, fullCommand);
        SimWorld.AdvanceSteps(ref world, default, 10, Dt);

        Assert.True(world.TryGetAirframeState(aircraft, out FlightState state, out _));
        // Post-lag actual state: dry 0.5 -> 1 with tau 0.5, AB 0 -> 1 with tau 0.3 for 10 ticks.
        double expectedDry = 1 - (0.5 * Math.Exp(-10 * Dt / 0.5));
        double expectedAb = 1 - Math.Exp(-10 * Dt / 0.3);
        Assert.Equal(expectedDry, state.Engine.DryPowerFrac, 12);
        Assert.Equal(expectedAb, state.Engine.AbPowerFrac, 12);
        // The command targets are (1, 1): well above the actual fractions at this instant.
        Assert.True(state.Engine.DryPowerFrac < 0.7 && state.Engine.AbPowerFrac < 0.3);

        double simTimeS = world.Tick * Dt;
        OpticalEnvironment environment = NightEnvironment(assets);
        RadiantPrimitive[] scene = CaptureRadiantScene(world, Astern, simTimeS, environment);
        Assert.Equal(3, scene.Length);
        ThermalSourceProfile actual = LiveProfile(definition, in state, atmosphere, simTimeS, throttleLin: 1.0);
        Assert.True(actual.EnginePowerDriven);
        Assert.Equal(expectedDry, actual.EngineDryPowerFrac, 12);
        Assert.Equal(expectedAb, actual.EngineAbPowerFrac, 12);
        RadiantPrimitive[] expected = Evaluate(actual, Astern);
        Assert.Equal(3, expected.Length);
        ComparePrimitives(expected, scene, 1e-9);
        // Authored afterburner_on: true is ignored: the live scene equals the engine-driven oracle.
        Assert.True(definition.ThermalSource!.Value.AfterburnerOn);

        // The scene is driven by the actual fractions, not by the command targets.
        ThermalSourceProfile commanded = actual with { EngineDryPowerFrac = 1.0, EngineAbPowerFrac = 1.0 };
        RadiantPrimitive[] commandScene = Evaluate(commanded, Astern);
        // The nozzle sits at the tail along the rotated body forward axis (the airframe has pitched in flight).
        double forwardX = FrameRotation.Rotate(state.BodyToWorld, new Vec3d(1, 0, 0)).X;
        double nozzleX = state.PositionM.X - (forwardX * definition.ThermalSource.Value.LengthM * 0.5);
        RadiantPrimitive nozzle = FindOpaque(scene, nozzleX);
        RadiantPrimitive commandNozzle = FindOpaque(commandScene, nozzleX);
        Assert.True(nozzle.GetIntensityWsr(SpectralBand.MwirCont) < commandNozzle.GetIntensityWsr(SpectralBand.MwirCont));
        RadiantPrimitive plume = FindPlume(scene);
        RadiantPrimitive commandPlume = FindPlume(commandScene);
        // The actual transient still carries a strong military SWIR component; the command targets do not.
        Assert.True(plume.GetIntensityWsr(SpectralBand.Swir) > commandPlume.GetIntensityWsr(SpectralBand.Swir) + 100.0);

        // Run to full afterburner: the live scene converges to the afterburner endpoint, where the
        // calibrated SWIR reference is below the military one (743 vs 2777 W/sr).
        SimWorld.AdvanceSteps(ref world, default, 1800, Dt);
        Assert.True(world.TryGetAirframeState(aircraft, out state, out _));
        Assert.Equal(1.0, state.Engine.DryPowerFrac, 9);
        Assert.Equal(1.0, state.Engine.AbPowerFrac, 9);
        simTimeS = world.Tick * Dt;
        scene = CaptureRadiantScene(world, Astern, simTimeS, environment);
        actual = LiveProfile(definition, in state, atmosphere, simTimeS, throttleLin: 1.0);
        expected = Evaluate(actual, Astern);
        ComparePrimitives(expected, scene, 1e-9);
        plume = FindPlume(scene);
        double scale = PlumeScale(actual, Astern);
        double abSwir = definition.ThermalSource.Value.PlumeSwirAfterburnerWsr * scale;
        double milSwir = definition.ThermalSource.Value.PlumeSwirMilWsr * scale;
        Assert.True(Math.Abs(plume.GetIntensityWsr(SpectralBand.Swir) - abSwir) <= 1e-6 * abSwir);
        Assert.True(plume.GetIntensityWsr(SpectralBand.Swir) < 0.5 * milSwir);
        Assert.True(plume.GetIntensityWsr(SpectralBand.MwirPlume) > 1000.0);
        Assert.True(FindOpaque(scene, state.PositionM.X).GetIntensityWsr(SpectralBand.MwirCont) > 0.0);
    }

    [Fact]
    public void WorldDualAtMilitaryIgnoresAuthoredAfterburnerWhileLegacyAirframeStillHonorsIt()
    {
        SimDefSet assets = DualAssets();
        IAtmosphereService atmosphere = assets.Atmospheres["air.simdef"];
        // Supersonic dash at about Mach 1.6 so Mach skin heating is a substantial part of the scene.
        FlightState initial = State(new Vec3d(510, 0, 0), 5000);
        OpticalEnvironment environment = NightEnvironment(assets);
        var military = new PlayerInput { ThrottleLin = 0.8 };

        // --- Dual airframe: u = u_mil is dry=1, AB=0. Authored afterburner_on: true must be ignored.
        AirframeDefinition dualDefinition = assets.Airframes["dual.simdef"];
        Assert.True(dualDefinition.ThermalSource!.Value.AfterburnerOn);
        SimWorld dualWorld = SimWorld.CreateMultiBody(Dt, 37UL, 8, 32, assets.ConfigSetHash);
        EntityHandle dual = dualWorld.SpawnAirframe(assets, "dual.simdef", "air.simdef", null, in initial);
        dualWorld.SetEoIrSunDirectionWorld(new Vec3d(0, 0, -1));
        dualWorld.SetAirframeInput(dual, military);
        SimWorld.AdvanceSteps(ref dualWorld, default, 20, Dt);
        Assert.True(dualWorld.TryGetAirframeState(dual, out FlightState dualState, out _));
        Assert.Equal(new DualRegimeState(true, 1.0, 0.0), dualState.Engine);
        double simTimeS = dualWorld.Tick * Dt;
        RadiantPrimitive[] dualScene = CaptureRadiantScene(dualWorld, Astern, simTimeS, environment);
        Assert.Equal(3, dualScene.Length);
        ThermalSourceProfile dualProfile = LiveProfile(dualDefinition, in dualState, atmosphere, simTimeS, throttleLin: 0.8);
        Assert.True(dualProfile.EnginePowerDriven);
        Assert.True(dualProfile.AfterburnerOn);
        ComparePrimitives(Evaluate(dualProfile, Astern), dualScene, 1e-9);

        RadiantPrimitive dualPlume = FindPlume(dualScene);
        double dualForwardX = FrameRotation.Rotate(dualState.BodyToWorld, new Vec3d(1, 0, 0)).X;
        RadiantPrimitive dualNozzle = FindOpaque(dualScene, dualState.PositionM.X - (dualForwardX * dualDefinition.ThermalSource.Value.LengthM * 0.5));
        RadiantPrimitive dualSkin = FindOpaque(dualScene, dualState.PositionM.X);
        Assert.True(dualState.VelocityMps.X > 400.0);
        Assert.True(dualSkin.GetIntensityWsr(SpectralBand.MwirCont) > 0.0);
        Assert.True(dualSkin.GetIntensityWsr(SpectralBand.Swir) > 0.0);
        Assert.True(dualPlume.GetIntensityWsr(SpectralBand.Swir) > 0.0);
        Assert.True(dualPlume.GetIntensityWsr(SpectralBand.MwirPlume) > 0.0);

        // Military endpoint: full military SWIR reference, 600 K nozzle. The authored AB flag would
        // instead have produced the 743 W/sr SWIR reference and the 840 K nozzle.
        double dualScale = PlumeScale(dualProfile, Astern);
        ThermalSourceProfile template = dualDefinition.ThermalSource.Value;
        Assert.True(Math.Abs(dualPlume.GetIntensityWsr(SpectralBand.Swir) - (template.PlumeSwirMilWsr * dualScale)) <= 1e-6 * template.PlumeSwirMilWsr * dualScale);
        Assert.True(dualPlume.GetIntensityWsr(SpectralBand.Swir) > 3.0 * template.PlumeSwirAfterburnerWsr * dualScale);
        double nozzleArea = ThermalSignatureModel.EvaluateNozzleCavityAreaM2(dualProfile, Astern);
        Assert.True(Math.Abs(dualNozzle.GetIntensityWsr(SpectralBand.MwirCont) -
            ThermalSignatureModel.GraybodyBandIntensityWsr(template.NozzleEmissivity, nozzleArea, SpectralBand.MwirCont, template.NozzleMilTemperatureK)) <=
            1e-6 * dualNozzle.GetIntensityWsr(SpectralBand.MwirCont));
        RadiantPrimitive abNozzle = AssertNozzleBands(EngineProfile(BaseProfile(), 1.0, 1.0), Astern, 1.0, 1.0);
        Assert.True(dualNozzle.GetIntensityWsr(SpectralBand.MwirCont) < abNozzle.GetIntensityWsr(SpectralBand.MwirCont));
        double skinTemperature = ThermalSignatureModel.ComputeSkinTemperatureK(dualProfile.AmbientTemperatureK, dualProfile.Mach,
            template.SkinRecoveryFactor);
        // The airframe has pitched slightly in flight, so the observer is a hair off the exact tail axis.
        double skinArea = ThermalSignatureModel.EvaluateSkinProjectedAreaM2(dualProfile, AspectTheta(dualProfile, Astern));
        Assert.True(Math.Abs(dualSkin.GetIntensityWsr(SpectralBand.MwirCont) -
            ThermalSignatureModel.GraybodyBandIntensityWsr(template.SkinEmissivity, skinArea, SpectralBand.MwirCont, skinTemperature)) <=
            1e-6 * dualSkin.GetIntensityWsr(SpectralBand.MwirCont));

        // --- Legacy airframe with the same authored afterburner_on: true still takes the legacy AB path.
        AirframeDefinition legacyDefinition = assets.Airframes["legacy.simdef"];
        Assert.True(legacyDefinition.ThermalSource!.Value.AfterburnerOn);
        Assert.False(legacyDefinition.HasDualRegimePropulsion);
        SimWorld legacyWorld = SimWorld.CreateMultiBody(Dt, 37UL, 8, 32, assets.ConfigSetHash);
        EntityHandle legacy = legacyWorld.SpawnAirframe(assets, "legacy.simdef", "air.simdef", null, in initial);
        legacyWorld.SetEoIrSunDirectionWorld(new Vec3d(0, 0, -1));
        legacyWorld.SetAirframeInput(legacy, military);
        SimWorld.AdvanceSteps(ref legacyWorld, default, 20, Dt);
        Assert.True(legacyWorld.TryGetAirframeState(legacy, out FlightState legacyState, out _));
        Assert.Equal(default, legacyState.Engine);
        double legacyTimeS = legacyWorld.Tick * Dt;
        RadiantPrimitive[] legacyScene = CaptureRadiantScene(legacyWorld, Astern, legacyTimeS, environment);
        Assert.Equal(3, legacyScene.Length);
        ThermalSourceProfile legacyProfile = LiveProfile(legacyDefinition, in legacyState, atmosphere, legacyTimeS, throttleLin: 0.8);
        Assert.False(legacyProfile.EnginePowerDriven);
        Assert.True(legacyProfile.AfterburnerOn);
        ComparePrimitives(Evaluate(legacyProfile, Astern), legacyScene, 1e-9);
        RadiantPrimitive legacyPlume = FindPlume(legacyScene);
        double legacyScale = PlumeScale(legacyProfile, Astern);
        Assert.True(Math.Abs(legacyPlume.GetIntensityWsr(SpectralBand.Swir) - (template.PlumeSwirAfterburnerWsr * legacyScale)) <=
            1e-6 * template.PlumeSwirAfterburnerWsr * legacyScale);
        Assert.True(legacyPlume.GetIntensityWsr(SpectralBand.Swir) < 0.5 * dualPlume.GetIntensityWsr(SpectralBand.Swir));
        Assert.True(legacyPlume.GetIntensityWsr(SpectralBand.MwirPlume) > dualPlume.GetIntensityWsr(SpectralBand.MwirPlume));
        double legacyForwardX = FrameRotation.Rotate(legacyState.BodyToWorld, new Vec3d(1, 0, 0)).X;
        RadiantPrimitive legacyNozzle = FindOpaque(legacyScene, legacyState.PositionM.X - (legacyForwardX * legacyDefinition.ThermalSource.Value.LengthM * 0.5));
        double legacyArea = ThermalSignatureModel.EvaluateNozzleCavityAreaM2(legacyProfile, Astern);
        Assert.True(Math.Abs(legacyNozzle.GetIntensityWsr(SpectralBand.MwirCont) -
            ThermalSignatureModel.GraybodyBandIntensityWsr(template.NozzleEmissivity, legacyArea, SpectralBand.MwirCont, template.NozzleAfterburnerTemperatureK)) <=
            1e-6 * legacyNozzle.GetIntensityWsr(SpectralBand.MwirCont));

        // --- Legacy airframe with afterburner_on: false follows the authored dry throttle instead.
        SimDefSet dryAssets = Assets(thermalAfterburner: false);
        SimWorld dryWorld = SimWorld.CreateMultiBody(Dt, 37UL, 8, 32, dryAssets.ConfigSetHash);
        EntityHandle dryLegacy = dryWorld.SpawnAirframe(dryAssets, "legacy.simdef", "air.simdef", null, in initial);
        dryWorld.SetEoIrSunDirectionWorld(new Vec3d(0, 0, -1));
        dryWorld.SetAirframeInput(dryLegacy, military);
        SimWorld.AdvanceSteps(ref dryWorld, default, 20, Dt);
        Assert.True(dryWorld.TryGetAirframeState(dryLegacy, out FlightState dryState, out _));
        double dryTimeS = dryWorld.Tick * Dt;
        RadiantPrimitive[] dryScene = CaptureRadiantScene(dryWorld, Astern, dryTimeS, environment);
        ThermalSourceProfile dryProfile = LiveProfile(dryAssets.Airframes["legacy.simdef"], in dryState,
            dryAssets.Atmospheres["air.simdef"], dryTimeS, throttleLin: 0.8);
        ComparePrimitives(Evaluate(dryProfile, Astern), dryScene, 1e-9);
        double dryScale = PlumeScale(dryProfile, Astern);
        Assert.True(Math.Abs(FindPlume(dryScene).GetIntensityWsr(SpectralBand.Swir) - (template.PlumeSwirMilWsr * 0.85 * dryScale)) <=
            1e-6 * template.PlumeSwirMilWsr * dryScale);
        Assert.True(FindPlume(dryScene).GetIntensityWsr(SpectralBand.Swir) < dualPlume.GetIntensityWsr(SpectralBand.Swir));
    }

    [Fact]
    public void FuelStarvedWorldDropsPlumeAndCoolsNozzleWhileFractionsStillRespond()
    {
        SimDefSet assets = DualAssets();
        AirframeDefinition definition = assets.Airframes["dual.simdef"];
        IAtmosphereService atmosphere = assets.Atmospheres["air.simdef"];
        double capacityKg = definition.Fuel!.Value.CapacityKg;
        FlightState initial = State(new Vec3d(510, 0, 0), 5000) with { FuelBurnedKg = capacityKg };
        SimWorld world = SimWorld.CreateMultiBody(Dt, 41UL, 8, 32, assets.ConfigSetHash);
        EntityHandle aircraft = world.SpawnAirframe(assets, "dual.simdef", "air.simdef", null, in initial);
        world.SetEoIrSunDirectionWorld(new Vec3d(0, 0, -1));
        world.SetAirframeInput(aircraft, new PlayerInput { ThrottleLin = 1.0 });
        SimWorld.AdvanceSteps(ref world, default, 30, Dt);

        Assert.True(world.TryGetAirframeState(aircraft, out FlightState state, out _));
        Assert.Equal(capacityKg, state.FuelBurnedKg);
        // Empty tank does not stop the stored fractions following the full-forward command, but
        // there is no combustion to radiate.
        Assert.True(state.Engine.DryPowerFrac > 0.99);
        Assert.True(state.Engine.AbPowerFrac > 0.5);

        double simTimeS = world.Tick * Dt;
        OpticalEnvironment environment = NightEnvironment(assets);
        RadiantPrimitive[] scene = CaptureRadiantScene(world, Astern, simTimeS, environment);
        Assert.DoesNotContain(scene, p => !p.IsOpaqueSolid);
        ThermalSourceProfile actual = LiveProfile(definition, in state, atmosphere, simTimeS, throttleLin: 1.0);
        Assert.True(actual.EnginePowerDriven);
        Assert.True(actual.EngineNoFuel);
        ComparePrimitives(Evaluate(actual, Astern), scene, 1e-9);

        double forwardX = FrameRotation.Rotate(state.BodyToWorld, new Vec3d(1, 0, 0)).X;
        double nozzleX = state.PositionM.X - (forwardX * definition.ThermalSource!.Value.LengthM * 0.5);
        RadiantPrimitive nozzle = FindOpaque(scene, nozzleX);
        RadiantPrimitive skin = FindOpaque(scene, state.PositionM.X);
        double nozzleArea = ThermalSignatureModel.EvaluateNozzleCavityAreaM2(actual, Astern);
        double coldNozzleMwir = ThermalSignatureModel.GraybodyBandIntensityWsr(definition.ThermalSource.Value.NozzleEmissivity,
            nozzleArea, SpectralBand.MwirCont, actual.AmbientTemperatureK);
        Assert.True(Math.Abs(nozzle.GetIntensityWsr(SpectralBand.MwirCont) - coldNozzleMwir) <= 1e-9 * coldNozzleMwir);
        Assert.True(skin.GetIntensityWsr(SpectralBand.MwirCont) > 0.0);
        Assert.True(skin.GetIntensityWsr(SpectralBand.Swir) > 0.0);

        // The same fractions with fuel would produce a hot nozzle and an exhaust plume. Only the
        // engine-coupled primitives change; the Mach-heated skin signature is identical.
        RadiantPrimitive[] fueledScene = Evaluate(actual with { EngineNoFuel = false }, Astern);
        Assert.Single(fueledScene, p => !p.IsOpaqueSolid);
        Assert.True(nozzle.GetIntensityWsr(SpectralBand.MwirCont) < FindOpaque(fueledScene, nozzleX).GetIntensityWsr(SpectralBand.MwirCont));
        RadiantPrimitive fueledSkin = FindOpaque(fueledScene, state.PositionM.X);
        foreach (SpectralBand band in new[] { SpectralBand.Swir, SpectralBand.MwirCont, SpectralBand.Lwir })
        {
            Assert.Equal(fueledSkin.GetIntensityWsr(band), skin.GetIntensityWsr(band), 12);
        }
    }

    [Fact]
    public void ValidateProfileEnforcesMonotonicNozzleTemperatures()
    {
        ThermalSourceProfile valid = BaseProfile() with
        {
            NozzleIdleTemperatureK = 500.0,
            NozzleMilTemperatureK = 600.0,
            NozzleAfterburnerTemperatureK = 800.0,
        };
        ThermalSignatureModel.ValidateProfile(in valid);

        ThermalSourceProfile equalTemps = valid with
        {
            NozzleIdleTemperatureK = 600.0,
            NozzleMilTemperatureK = 600.0,
            NozzleAfterburnerTemperatureK = 600.0,
        };
        ThermalSignatureModel.ValidateProfile(in equalTemps);

        ThermalSourceProfile idleAboveMil = valid with { NozzleIdleTemperatureK = 650.0 };
        Assert.Throws<ArgumentOutOfRangeException>(() => ThermalSignatureModel.ValidateProfile(in idleAboveMil));

        ThermalSourceProfile milAboveAb = valid with { NozzleMilTemperatureK = 850.0 };
        Assert.Throws<ArgumentOutOfRangeException>(() => ThermalSignatureModel.ValidateProfile(in milAboveAb));
    }

    [Fact]
    public void MidFlightFuelExhaustionTransitionsLiveSceneAndMatchesCloneSnapshotHash()
    {
        SimDefSet assets = DualAssets();
        AirframeDefinition definition = assets.Airframes["dual.simdef"];
        IAtmosphereService atmosphere = assets.Atmospheres["air.simdef"];
        double capacityKg = definition.Fuel!.Value.CapacityKg;

        // Start with 0.08 kg of fuel left so the live fighter burns through it mid-flight.
        FlightState initial = State(new Vec3d(510, 0, 0), 5000) with
        {
            FuelBurnedKg = capacityKg - 0.08,
            Engine = new DualRegimeState(true, 1.0, 1.0),
        };
        SimWorld world = SimWorld.CreateMultiBody(Dt, 59UL, 8, 32, assets.ConfigSetHash);
        EntityHandle aircraft = world.SpawnAirframe(assets, "dual.simdef", "air.simdef", null, in initial);
        world.SetEoIrSunDirectionWorld(new Vec3d(0, 0, -1));
        world.SetAirframeInput(aircraft, new PlayerInput { ThrottleLin = 1.0 });
        OpticalEnvironment environment = NightEnvironment(assets);

        // Step 1: still has fuel -> plume present, hot nozzle.
        SimWorld.AdvanceSteps(ref world, default, 1, Dt);
        Assert.True(world.TryGetAirframeState(aircraft, out FlightState fueledState, out _));
        Assert.True(fueledState.FuelBurnedKg < capacityKg);
        RadiantPrimitive[] fueledScene = CaptureRadiantScene(world, Astern, world.Tick * Dt, environment);
        Assert.Single(fueledScene, p => !p.IsOpaqueSolid);

        // Step until fuel crosses to capacity.
        int exhaustedAtStep = -1;
        for (int step = 2; step <= 60; step++)
        {
            SimWorld.AdvanceSteps(ref world, default, 1, Dt);
            Assert.True(world.TryGetAirframeState(aircraft, out FlightState current, out _));
            if (current.FuelBurnedKg >= capacityKg)
            {
                exhaustedAtStep = step;
                break;
            }
        }
        Assert.True(exhaustedAtStep > 1, "Expected mid-flight fuel exhaustion within 60 steps.");

        // Snapshot, clone, and state-hash across exhaustion match bit-for-bit.
        SimWorld clone = SimWorld.CreateMultiBody(Dt, 0UL, 8, 32, assets.ConfigSetHash);
        SimWorld.CloneForScratch(in world, ref clone);
        SimSnapshot snapshot = SimWorld.CaptureSnapshot(in world);
        SimWorld restored = SimWorld.CreateMultiBody(Dt, 0UL, 8, 32, assets.ConfigSetHash);
        Assert.True(SimWorld.TryRestoreSnapshot(in snapshot, ref restored));

        byte[] liveHash = new byte[32];
        byte[] cloneHash = new byte[32];
        byte[] restoredHash = new byte[32];
        SimWorld.ComputeStateHash(in world, liveHash);
        SimWorld.ComputeStateHash(in clone, cloneHash);
        SimWorld.ComputeStateHash(in restored, restoredHash);
        Assert.Equal(liveHash, cloneHash);
        Assert.Equal(liveHash, restoredHash);

        // Live scene now omits the plume and drops nozzle temperature to ambient.
        Assert.True(world.TryGetAirframeState(aircraft, out FlightState dryState, out _));
        double dryTimeS = world.Tick * Dt;
        RadiantPrimitive[] exhaustedScene = CaptureRadiantScene(world, Astern, dryTimeS, environment);
        Assert.DoesNotContain(exhaustedScene, p => !p.IsOpaqueSolid);
        ThermalSourceProfile expectedProfile = LiveProfile(definition, in dryState, atmosphere, dryTimeS, throttleLin: 1.0);
        Assert.True(expectedProfile.EngineNoFuel);
        ComparePrimitives(Evaluate(expectedProfile, Astern), exhaustedScene, 1e-9);

        // Zero-dt FlightDynamics.Step guard: preserves state, fuel, engine fractions, and produces a finite scene.
        var setup = new FlightSetup(definition, atmosphere, "dual.simdef", "air.simdef");
        FlightState zeroDtAfter = FlightDynamics.Step(setup, dryState, new PlayerInput { ThrottleLin = 1.0 }, dryTimeS, dt: 0.0, out _);
        Assert.Equal(dryState, zeroDtAfter);
    }

    // ---------------------------------------------------------------------------------------------
    // Helpers.
    // ---------------------------------------------------------------------------------------------

    private const string FuelBlock = """
        fuel:
          capacity_kg: 400
          full_inertia: { x_kg_m2: 1800, y_kg_m2: 2300, z_kg_m2: 3400 }
          full_cg_shift_x_m: 0.3

        """;

    private const string DualBlock = """
        dual_regime_propulsion:
          mil_throttle: 0.8
          ab_min_fraction: 0.0
          dry_lag_up_s: 0.5
          dry_lag_down_s: 0.7
          ab_lag_up_s: 0.3
          ab_lag_down_s: 0.4
          dry_idle_thrust_table:
            mach: [0.0, 1.0, 2.0]
            rows:
              - { altitude_m: 0, thrust_n: [3000, 3600, 4200] }
              - { altitude_m: 10000, thrust_n: [1200, 1500, 1800] }
          dry_mil_thrust_table:
            mach: [0.0, 1.0, 2.0]
            rows:
              - { altitude_m: 0, thrust_n: [9000, 10800, 12600] }
              - { altitude_m: 10000, thrust_n: [3600, 4500, 5400] }
          tsfc_dry_kg_per_n_s_table:
            mach: [0.0, 1.0, 2.0]
            rows:
              - { altitude_m: 0, tsfc_kg_per_n_s: [0.000091552734375, 0.0001068115234375, 0.0001220703125] }
              - { altitude_m: 10000, tsfc_kg_per_n_s: [0.0000762939453125, 0.000091552734375, 0.0001068115234375] }
          ab_max_thrust_table:
            mach: [0.0, 1.0, 2.0]
            rows:
              - { altitude_m: 0, thrust_n: [24000, 27000, 30000] }
              - { altitude_m: 10000, thrust_n: [9600, 11400, 13200] }
          tsfc_ab_total_kg_per_n_s_table:
            mach: [0.0, 1.0, 2.0]
            rows:
              - { altitude_m: 0, tsfc_kg_per_n_s: [0.00030517578125, 0.0003204345703125, 0.000335693359375] }
              - { altitude_m: 10000, tsfc_kg_per_n_s: [0.0002899169921875, 0.00030517578125, 0.0003204345703125] }

        """;

    private static ThermalSourceProfile BaseProfile() => ThermalSourceProfile.DefaultAircraft with
    {
        PositionM = AircraftPos,
        VelocityMps = new Vec3d(200, 0, 0),
        // Identity attitude: body forward is world +X, so the astern observer sits on the tail axis.
        // (FrameRotation.BodyToWorld(0, 0, 0) is not identity; it maps body forward to world +Y.)
        BodyToWorld = new Quatd(0, 0, 0, 1),
        AmbientTemperatureK = 250.0,
        AmbientPressurePa = 101_325.0,
        Mach = 1.5,
        ThrottleLin = 0.4,
        AfterburnerOn = false,
    };

    private static ThermalSourceProfile PlumeOnly(ThermalSourceProfile profile) => profile with
    {
        NozzleExitAreaM2 = 0.0,
        SkinPlanformAreaM2 = 0.0,
        SkinFrontalAreaM2 = 0.0,
        IntakeCompressorAreaM2 = 0.0,
    };

    private static ThermalSourceProfile EngineProfile(ThermalSourceProfile template, double dry, double ab,
        bool authoredAfterburner = false, double throttle = 0.0) => template with
        {
            EnginePowerDriven = true,
            EngineDryPowerFrac = dry,
            EngineAbPowerFrac = ab,
            AfterburnerOn = authoredAfterburner,
            ThrottleLin = throttle,
        };

    private static double Temperature(ThermalSourceProfile profile, double dry, double ab) =>
        profile.NozzleIdleTemperatureK
        + (dry * (profile.NozzleMilTemperatureK - profile.NozzleIdleTemperatureK))
        + (ab * (profile.NozzleAfterburnerTemperatureK - profile.NozzleMilTemperatureK));

    private static RadiantPrimitive[] Evaluate(ThermalSourceProfile profile, Vec3d observer)
    {
        Span<RadiantPrimitive> buffer = stackalloc RadiantPrimitive[ThermalSignatureModel.MaxPrimitivesPerSource];
        int count = ThermalSignatureModel.EvaluatePrimitives(new ReadOnlySpan<ThermalSourceProfile>(in profile), observer, buffer);
        Assert.InRange(count, 0, buffer.Length);
        return buffer[..count].ToArray();
    }

    private static RadiantPrimitive Plume(RadiantPrimitive[] primitives) =>
        Assert.Single(primitives, p => !p.IsOpaqueSolid);

    private static RadiantPrimitive Nozzle(RadiantPrimitive[] primitives) =>
        Assert.Single(primitives, p => p.IsOpaqueSolid && p.PositionM.X < AircraftPos.X);

    private static RadiantPrimitive Skin(RadiantPrimitive[] primitives) =>
        Assert.Single(primitives, p => p.IsOpaqueSolid && p.PositionM.X == AircraftPos.X);

    private static RadiantPrimitive FindPlume(RadiantPrimitive[] primitives) =>
        Assert.Single(primitives, p => !p.IsOpaqueSolid);

    private static RadiantPrimitive FindOpaque(RadiantPrimitive[] primitives, double positionX) =>
        Assert.Single(primitives, p => p.IsOpaqueSolid && Math.Abs(p.PositionM.X - positionX) <= 1e-9);

    private static double PlumeScale(ThermalSourceProfile profile, Vec3d observer)
    {
        double dx = observer.X - profile.PositionM.X;
        double dy = observer.Y - profile.PositionM.Y;
        double dz = observer.Z - profile.PositionM.Z;
        double distance = Math.Sqrt((dx * dx) + (dy * dy) + (dz * dz));
        Vec3d forward = FrameRotation.Rotate(profile.BodyToWorld, new Vec3d(1, 0, 0));
        double cosTheta = Math.Clamp(((-forward.X * dx) + (-forward.Y * dy) + (-forward.Z * dz)) / distance, -1.0, 1.0);
        double sinTheta = Math.Sqrt(Math.Max(0.0, 1.0 - (cosTheta * cosTheta)));
        double pressureScale = Math.Pow(Math.Clamp(profile.AmbientPressurePa / ThermalSignatureModel.StandardPressurePa, 0.0, 100.0),
            profile.PlumePressureExponent);
        double aspectScale = profile.PlumeAspectBase + ((1.0 - profile.PlumeAspectBase) * sinTheta);
        double occlusion = ThermalSignatureModel.EvaluatePlumeOcclusionFactor(profile, observer);
        return pressureScale * aspectScale * (1.0 - occlusion);
    }

    private static double AspectTheta(ThermalSourceProfile profile, Vec3d observer)
    {
        double dx = observer.X - profile.PositionM.X;
        double dy = observer.Y - profile.PositionM.Y;
        double dz = observer.Z - profile.PositionM.Z;
        double distance = Math.Sqrt((dx * dx) + (dy * dy) + (dz * dz));
        Vec3d forward = FrameRotation.Rotate(profile.BodyToWorld, new Vec3d(1, 0, 0));
        double cosTheta = Math.Clamp(((-forward.X * dx) + (-forward.Y * dy) + (-forward.Z * dz)) / distance, -1.0, 1.0);
        return Math.Acos(cosTheta);
    }

    private static void AssertBand(in RadiantPrimitive primitive, SpectralBand band, double expected)
    {
        double actual = primitive.GetIntensityWsr(band);
        Assert.True(actual >= 0.0, $"{band} must stay nonnegative; got {actual:R}.");
        double tolerance = 1e-9 * Math.Max(1.0, Math.Abs(expected));
        Assert.True(Math.Abs(actual - expected) <= tolerance,
            $"{band}: expected {expected:R} W/sr, got {actual:R} W/sr (tolerance {tolerance:R}).");
    }

    private static RadiantPrimitive AssertPlumeBands(ThermalSourceProfile profile, Vec3d observer, double dry, double ab)
    {
        RadiantPrimitive plume = Plume(Evaluate(profile, observer));
        Assert.False(plume.IsOpaqueSolid);
        double scale = PlumeScale(profile, observer);
        double milWeight = (1.0 - ab) * (0.25 + (0.75 * dry));
        AssertBand(plume, SpectralBand.Swir, ((milWeight * profile.PlumeSwirMilWsr) + (ab * profile.PlumeSwirAfterburnerWsr)) * scale);
        AssertBand(plume, SpectralBand.MwirCont, ((milWeight * profile.PlumeMwirContMilWsr) + (ab * profile.PlumeMwirContAfterburnerWsr)) * scale);
        AssertBand(plume, SpectralBand.MwirPlume, ((milWeight * profile.PlumeMwirPlumeMilWsr) + (ab * profile.PlumeMwirPlumeAfterburnerWsr)) * scale);
        Assert.Equal(0.0, plume.GetIntensityWsr(SpectralBand.Uvc));
        Assert.Equal(0.0, plume.GetIntensityWsr(SpectralBand.NearUv));
        Assert.Equal(0.0, plume.GetIntensityWsr(SpectralBand.Lwir));
        Assert.True(plume.TotalRadiometricIntensityWsr >= 0.0);
        return plume;
    }

    private static RadiantPrimitive AssertNozzleBands(ThermalSourceProfile profile, Vec3d observer, double dry, double ab)
    {
        RadiantPrimitive nozzle = Nozzle(Evaluate(profile, observer));
        Assert.True(nozzle.IsOpaqueSolid);
        double temperature = Temperature(profile, dry, ab);
        double area = ThermalSignatureModel.EvaluateNozzleCavityAreaM2(profile, observer);
        Assert.Equal(area, nozzle.ProjectedAreaM2, 12);
        AssertBand(nozzle, SpectralBand.Swir,
            ThermalSignatureModel.GraybodyBandIntensityWsr(profile.NozzleEmissivity, area, SpectralBand.Swir, temperature));
        AssertBand(nozzle, SpectralBand.MwirCont,
            ThermalSignatureModel.GraybodyBandIntensityWsr(profile.NozzleEmissivity, area, SpectralBand.MwirCont, temperature));
        AssertBand(nozzle, SpectralBand.Lwir,
            ThermalSignatureModel.GraybodyBandIntensityWsr(profile.NozzleEmissivity, area, SpectralBand.Lwir, temperature));
        Assert.Equal(0.0, nozzle.GetIntensityWsr(SpectralBand.Uvc));
        Assert.Equal(0.0, nozzle.GetIntensityWsr(SpectralBand.NearUv));
        Assert.Equal(0.0, nozzle.GetIntensityWsr(SpectralBand.MwirPlume));
        return nozzle;
    }

    private static void ComparePrimitives(RadiantPrimitive[] expected, RadiantPrimitive[] actual, double relativeTolerance)
    {
        Assert.Equal(expected.Length, actual.Length);
        for (int index = 0; index < expected.Length; index++)
        {
            Assert.Equal(expected[index].IsOpaqueSolid, actual[index].IsOpaqueSolid);
            Assert.Equal(expected[index].PositionM.X, actual[index].PositionM.X, 9);
            Assert.Equal(expected[index].PositionM.Y, actual[index].PositionM.Y, 9);
            Assert.Equal(expected[index].PositionM.Z, actual[index].PositionM.Z, 9);
            Assert.Equal(expected[index].ProjectedAreaM2, actual[index].ProjectedAreaM2, 9);
            foreach (SpectralBand band in new[]
                     { SpectralBand.Uvc, SpectralBand.NearUv, SpectralBand.Swir, SpectralBand.MwirCont, SpectralBand.MwirPlume, SpectralBand.Lwir })
            {
                double want = expected[index].GetIntensityWsr(band);
                double got = actual[index].GetIntensityWsr(band);
                Assert.True(Math.Abs(want - got) <= relativeTolerance * Math.Max(1.0, Math.Abs(want)),
                    $"primitive[{index}] {(actual[index].IsOpaqueSolid ? "opaque" : "plume")} {band}: expected {want:R}, got {got:R}.");
            }
        }
    }

    private static SimDefSet DualAssets() => Assets(thermalAfterburner: true);

    private static SimDefSet Assets(bool thermalAfterburner)
    {
        string source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "synthetic-airframe.yaml"));
        string thermal = "\nthermal_source:\n  profile: default_aircraft\n  afterburner_on: " +
            (thermalAfterburner ? "true" : "false") + "\n";
        string dualYaml = source.Replace("maximum_thrust_n: 1800\n", string.Empty, StringComparison.Ordinal) +
            "\n" + FuelBlock + DualBlock + thermal;
        string legacyYaml = source + "\n" + FuelBlock + "  maximum_flow_kg_per_s: 24\n" + thermal;
        byte[] air = ConfigBaker.Bake(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "air.yaml")));
        return SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>>
        {
            ["air.simdef"] = air,
            ["dual.simdef"] = ConfigBaker.Bake(dualYaml),
            ["legacy.simdef"] = ConfigBaker.Bake(legacyYaml),
        });
    }

    private static FlightState State(Vec3d velocity, double altitudeM) =>
        new(new Vec3d(0, 0, altitudeM), velocity, new Quatd(0, 0, 0, 1), default);

    private static OpticalEnvironment NightEnvironment(SimDefSet assets) => new()
    {
        Atmosphere = assets.Atmospheres["air.simdef"],
        SunDirectionWorld = new Vec3d(0, 0, -1),
    };

    // Reconstructs the runtime profile exactly as SimWorld.BuildRadiantScene does from the live state.
    private static ThermalSourceProfile LiveProfile(AirframeDefinition definition, in FlightState state,
        IAtmosphereService atmosphere, double simTimeS, double throttleLin)
    {
        ThermalSourceProfile template = definition.ThermalSource!.Value;
        AtmosphereSample air = atmosphere.Sample(state.PositionM, simTimeS);
        double pressure = air.DensityKgM3 * 287.05287 * air.TemperatureK;
        double speed = Math.Sqrt((state.VelocityMps.X * state.VelocityMps.X) + (state.VelocityMps.Y * state.VelocityMps.Y) +
            (state.VelocityMps.Z * state.VelocityMps.Z));
        double mach = air.SpeedOfSoundMps > 1e-9 ? speed / air.SpeedOfSoundMps : 0.0;
        ThermalSourceProfile profile = template with
        {
            PositionM = state.PositionM,
            VelocityMps = state.VelocityMps,
            BodyToWorld = state.BodyToWorld,
            AmbientTemperatureK = air.TemperatureK,
            AmbientPressurePa = pressure,
            Mach = mach,
            ThrottleLin = Math.Clamp(throttleLin, 0.0, 1.0),
            AfterburnerOn = template.AfterburnerOn,
        };
        if (definition.HasDualRegimePropulsion)
        {
            bool hasFuel = definition.Fuel is { } tank && Math.Max(tank.CapacityKg - state.FuelBurnedKg, 0.0) > 0.0;
            profile = profile with
            {
                EnginePowerDriven = true,
                EngineDryPowerFrac = state.Engine.DryPowerFrac,
                EngineAbPowerFrac = state.Engine.AbPowerFrac,
                EngineNoFuel = !hasFuel,
            };
        }

        return profile;
    }

    // Captures the real private SimWorld.BuildRadiantScene output without touching world state.
    private static RadiantPrimitive[] CaptureRadiantScene(SimWorld world, Vec3d receiverPosM, double simTimeS,
        OpticalEnvironment environment)
    {
        MethodInfo build = typeof(SimWorld).GetMethod("BuildRadiantScene", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("SimWorld.BuildRadiantScene was not found.");
        object?[] arguments = [7, receiverPosM, simTimeS, environment];
        int count = (int)(build.Invoke(world, arguments)
            ?? throw new InvalidOperationException("SimWorld.BuildRadiantScene returned null."));
        FieldInfo scratchField = typeof(SimWorld).GetField("eoIrPrimitiveScratch", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("SimWorld.eoIrPrimitiveScratch was not found.");
        var scratch = (RadiantPrimitive[])(scratchField.GetValue(world)
            ?? throw new InvalidOperationException("The world's EO/IR primitive scratch buffer is not allocated."));
        Assert.InRange(count, 0, scratch.Length);
        return scratch.AsSpan(0, count).ToArray();
    }
}
