using System;
using System.Collections.Generic;
using System.Linq;
using SimCore;

namespace SimCli;

public static class OrdnancePhysicsLint
{
    private const double StandardGravityMps2 = 9.80665;
    private const double SupersonicDragRiseWarnFactor = 1.25;
    private const double SupersonicDragMagnitudeWarn = 2.0;
    private const double MinSolidVacuumIspS = 150.0;
    private const double MaxSolidVacuumIspS = 300.0;

    private static readonly double[] TransonicSampleMach = [0.8, 0.9, 1.0, 1.1, 1.15, 1.2, 1.3, 1.4];
    private static readonly double[] SupersonicSampleMach = [2.0, 2.5, 3.0, 4.0];

    /// <summary>
    /// Collects non-blocking authoring sanity warnings across all ordnance definitions in a config set.
    /// Hard mathematical invariants remain enforced in <see cref="OrdnanceDefinition"/> and <see cref="ConfigBaker"/>.
    /// </summary>
    public static IReadOnlyList<string> CollectWarnings(SimDefSet set)
    {
        ArgumentNullException.ThrowIfNull(set);

        var warnings = new List<string>();
        foreach (string key in set.Ordnances.Keys.OrderBy(static k => k, StringComparer.Ordinal))
        {
            OrdnanceDefinition def = set.Ordnances[key];
            CheckSupersonicDrag(key, def, warnings);
            CheckMotorSpecificImpulse(key, def, warnings);
        }

        return warnings;
    }

    private static void CheckSupersonicDrag(string key, OrdnanceDefinition def, List<string> warnings)
    {
        double peakTransonic = 0.0;
        foreach (double mach in TransonicSampleMach)
        {
            peakTransonic = Math.Max(peakTransonic, def.CxK * def.EvaluateCd(mach));
        }

        double worstWallRatio = 0.0;
        double worstWallMach = 0.0;
        double worstWallCd = 0.0;
        double worstMagCd = 0.0;
        double worstMagMach = 0.0;

        foreach (double mach in SupersonicSampleMach)
        {
            double cdEff = def.CxK * def.EvaluateCd(mach);
            if (peakTransonic > 0.0)
            {
                double ratio = cdEff / peakTransonic;
                if (ratio > SupersonicDragRiseWarnFactor && ratio > worstWallRatio)
                {
                    worstWallRatio = ratio;
                    worstWallMach = mach;
                    worstWallCd = cdEff;
                }
            }

            if (cdEff > SupersonicDragMagnitudeWarn && cdEff > worstMagCd)
            {
                worstMagCd = cdEff;
                worstMagMach = mach;
            }
        }

        if (worstWallRatio > 0.0)
        {
            warnings.Add(FormattableString.Invariant(
                $"WARNING: {key}: supersonic effective Cd0 rises to {worstWallCd:F2} at M={worstWallMach:F1} ({worstWallRatio:F2}x transonic peak {peakTransonic:F2}); check for an unphysical drag wall."));
        }

        if (worstMagCd > 0.0)
        {
            warnings.Add(FormattableString.Invariant(
                $"WARNING: {key}: supersonic effective Cd0 is {worstMagCd:F2} at M={worstMagMach:F1} (>{SupersonicDragMagnitudeWarn:F1}); check cx_k_lin and drag_curve magnitude."));
        }
    }

    private static void CheckMotorSpecificImpulse(string key, OrdnanceDefinition def, List<string> warnings)
    {
        for (int i = 0; i < def.MotorStages.Length; i++)
        {
            OrdnanceMotorStage stage = def.MotorStages[i];
            double vacuumIspS = stage.VacuumThrustN * stage.BurnTimeS / (stage.PropellantMassKg * StandardGravityMps2);
            if (vacuumIspS < MinSolidVacuumIspS || vacuumIspS > MaxSolidVacuumIspS)
            {
                warnings.Add(FormattableString.Invariant(
                    $"WARNING: {key}: motor stage {i} vacuum Isp is {vacuumIspS:F1} s (outside typical solid band {MinSolidVacuumIspS:F0}-{MaxSolidVacuumIspS:F0} s); verify thrust, burn_time_s, and propellant_mass_kg."));
            }
        }
    }
}
