using System;
using System.Collections.Generic;
using System.Globalization;

namespace AircraftTuner.Engine;

/// <summary>Names, units and display metadata for every deterministic scenario metric.</summary>
public static class MetricCatalog
{
    public const string LoadFactor = "load_factor";
    public const string PitchRate = "pitch_rate_dps";
    public const string RollRate = "roll_rate_dps";
    public const string YawRate = "yaw_rate_dps";
    public const string Sideslip = "sideslip_deg";
    public const string Alpha = "alpha_deg";

    public static readonly string[] Channels =
    [
        LoadFactor,
        PitchRate,
        RollRate,
        YawRate,
        Sideslip,
        Alpha,
    ];

    private static readonly Dictionary<string, double> ChannelFloors = new(StringComparer.Ordinal)
    {
        [LoadFactor] = 0.005,
        [PitchRate] = 0.05,
        [RollRate] = 0.05,
        [YawRate] = 0.05,
        [Sideslip] = 0.02,
        [Alpha] = 0.02,
    };

    private static readonly Dictionary<string, string> ChannelUnits = new(StringComparer.Ordinal)
    {
        [LoadFactor] = "g",
        [PitchRate] = "deg/s",
        [RollRate] = "deg/s",
        [YawRate] = "deg/s",
        [Sideslip] = "deg",
        [Alpha] = "deg",
    };

    private static readonly string[] ChannelSuffixes =
    [
        "initial",
        "min",
        "max",
        "peak_abs",
        "final",
        "final_abs",
        "amplitude",
        "peak_to_peak",
        "late_peak_to_peak",
        "late_amplitude_ratio",
        "late_quadratic_residual_ratio",
        "settling_time_s",
        "overshoot_ratio",
        "onset_time_s",
        "rise_time_s",
        "late_zero_crossings",
    ];

    private static readonly (string Name, string Unit)[] ControlMetrics =
    [
        ("state_finite", "bool"),
        ("aero_flags_none", "bool"),
        ("stick_saturation_fraction", "fraction"),
        ("surface_saturation_fraction", "fraction"),
        ("pitch_surface_saturation_fraction", "fraction"),
        ("roll_surface_saturation_fraction", "fraction"),
        ("yaw_surface_saturation_fraction", "fraction"),
        ("max_slew_usage_fraction", "fraction"),
        ("slew_saturation_fraction", "fraction"),
        ("load_factor_target_attainment_ratio", "ratio"),
        ("mean_specific_excess_power_mps", "m/s"),
        ("final_specific_excess_power_mps", "m/s"),
        ("pitch_elevator_reversal_count", "count"),
        ("load_factor_step_overshoot_pct", "%"),
        ("load_factor_step_overshoot_g", "g"),
        ("load_factor_settling_time_from_reversal_s", "s"),
        ("pitch_reversal_onset_s", "s"),
    ];

    private static readonly string[] AllMetrics = BuildAll();
    private static readonly HashSet<string> AllSet = new(AllMetrics, StringComparer.Ordinal);
    private static readonly Dictionary<string, string> Units = BuildUnits();

    public static IReadOnlyList<string> All => AllMetrics;

    public static bool IsKnown(string name) => AllSet.Contains(name);

    public static string UnitOf(string name) => Units.TryGetValue(name, out string? unit) ? unit : string.Empty;

    public static double FloorOf(string channel) => ChannelFloors[channel];

    public static double Normalize(double value)
    {
        // Every deterministic metric is finite; normalize negative zero so CSV/JSON bytes stay stable.
        return value == 0.0 ? 0.0 : value;
    }

    public static string Format(double value) => Normalize(value).ToString("R", CultureInfo.InvariantCulture);

    private static string[] BuildAll()
    {
        var names = new List<string>();
        foreach (string channel in Channels)
        {
            foreach (string suffix in ChannelSuffixes)
            {
                names.Add(channel + "_" + suffix);
            }
        }

        foreach ((string name, _) in ControlMetrics)
        {
            names.Add(name);
        }

        names.Sort(StringComparer.Ordinal);
        return names.ToArray();
    }

    private static Dictionary<string, string> BuildUnits()
    {
        var units = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string channel in Channels)
        {
            foreach (string suffix in ChannelSuffixes)
            {
                string unit = suffix switch
                {
                    "initial" or "min" or "max" or "peak_abs" or "final" or "final_abs" or "amplitude" or "peak_to_peak" or "late_peak_to_peak" => ChannelUnits[channel],
                    "settling_time_s" or "onset_time_s" or "rise_time_s" => "s",
                    "late_zero_crossings" => "count",
                    _ => "ratio",
                };
                units[channel + "_" + suffix] = unit;
            }
        }

        foreach ((string name, string unit) in ControlMetrics)
        {
            units[name] = unit;
        }

        return units;
    }
}
