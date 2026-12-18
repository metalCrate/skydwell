using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using SimCore;
using SimCore.Contracts;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;
using YamlDotNet.RepresentationModel;

namespace SimCli;

public sealed class DlzGridConfig
{
    public required double[] LaunchAltitudesM { get; init; }
    public required double[] LaunchMachs { get; init; }
    public required double[] TargetAltitudesM { get; init; }
    public required double[] TargetMachs { get; init; }
    public required double[] TargetAspectsRad { get; init; }
    public required double MinRangeM { get; init; }
    public required double MaxRangeM { get; init; }
    public required int SearchSteps { get; init; }
    public required double MaxFlightS { get; init; }
    public required double Dt { get; init; }
    public required double EvasionAccelG { get; init; }
    public required WarheadParameters Warhead { get; init; }
    /// <summary>Optional propulsion/battery energy lifetime from launch; infinity = legacy max_flight_s only.</summary>
    public double MaxBatteryS { get; init; } = double.PositiveInfinity;
    /// <summary>When true, DLZ cells count only detonations that destroy the target airframe (lethal kill), not any detonation.</summary>
    public bool RequireLethalKill { get; init; }
    /// <summary>Optional datalink/track cue latency from launch; zero is the legacy perfect real-time truth cue.</summary>
    public double DatalinkLatencyS { get; init; }
    /// <summary>Optional active-seeker acquisition range; outside it the datalink/INS cue (with latency) guides. Infinity = legacy always-current track.</summary>
    public double SeekerAcquisitionRangeM { get; init; } = double.PositiveInfinity;
    /// <summary>Optional continuous in-basket dwell required before the seeker supplies the terminal track; zero = immediate lock on entering the basket.</summary>
    public double SeekerLockTimeS { get; init; }
    /// <summary>Optional per-axis position noise sigma (m) on the datalink cue track; zero = legacy noiseless cue.</summary>
    public double DatalinkTrackNoiseM { get; init; }
    /// <summary>Optional per-axis position noise sigma (m) on active-seeker track ticks; zero = legacy noiseless seeker track.</summary>
    public double SeekerTrackNoiseM { get; init; }
    /// <summary>Optional constant world-frame datalink cue position bias (m); default zero.</summary>
    public Vec3d DatalinkTrackBiasM { get; init; }
    /// <summary>Optional constant world-frame drift rate (m/s) for the datalink cue bias, growing linearly with flight time; zero = legacy constant/no bias.</summary>
    public Vec3d DatalinkTrackBiasRateMps { get; init; }
    /// <summary>Optional constant world-frame position bias (m) on active-seeker track ticks; zero = legacy unbiased seeker track.</summary>
    public Vec3d SeekerTrackBiasM { get; init; }
    /// <summary>Optional constant world-frame velocity bias (m/s) on the datalink/INS cue track velocity; zero = legacy unbiased cue velocity.</summary>
    public Vec3d DatalinkTrackVelocityBiasMps { get; init; }
    /// <summary>Optional constant world-frame velocity bias (m/s) on active-seeker track velocity; zero = legacy true target velocity.</summary>
    public Vec3d SeekerTrackVelocityBiasMps { get; init; }
    /// <summary>Optional exponential decay rate (1/s) of the deterministic world-frame datalink cue velocity bias with elapsed flight time; zero = legacy constant bias (no decay).</summary>
    public double DatalinkTrackVelocityBiasDecayPerS { get; init; }
    /// <summary>Optional exponential decay rate (1/s) of the deterministic world-frame active-seeker velocity bias with elapsed flight time; zero = legacy constant bias (no decay).</summary>
    public double SeekerTrackVelocityBiasDecayPerS { get; init; }
    /// <summary>Optional angular frequency (rad/s) of sinusoidal modulation cos(omega*t) of the deterministic world-frame datalink cue velocity bias; zero = legacy unmodulated bias.</summary>
    public double DatalinkTrackVelocityBiasOscillationRadPerS { get; init; }
    /// <summary>Optional angular frequency (rad/s) of sinusoidal modulation cos(omega*t) of the deterministic world-frame active-seeker velocity bias; zero = legacy unmodulated bias.</summary>
    public double SeekerTrackVelocityBiasOscillationRadPerS { get; init; }
    /// <summary>Optional phase offset (rad) in cos(omega*t + phase) of deterministic world-frame datalink cue velocity bias modulation; zero = legacy zero-phase cosine.</summary>
    public double DatalinkTrackVelocityBiasOscillationPhaseRad { get; init; }
    /// <summary>Optional phase offset (rad) in cos(omega*t + phase) of deterministic world-frame active-seeker velocity bias modulation; zero = legacy zero-phase cosine.</summary>
    public double SeekerTrackVelocityBiasOscillationPhaseRad { get; init; }
    /// <summary>Optional dimensionless amplitude in [0, 1] of nonnegative multiplicative sinusoidal velocity scale-error modulation (1 + amplitude*sin(omega*t)); zero = no oscillatory scale error.</summary>
    public double DatalinkTrackVelocityScaleErrorOscillationAmplitude { get; init; }
    /// <summary>Optional dimensionless amplitude in [0, 1] of nonnegative multiplicative sinusoidal velocity scale-error modulation (1 + amplitude*sin(omega*t)); zero = no oscillatory scale error.</summary>
    public double SeekerTrackVelocityScaleErrorOscillationAmplitude { get; init; }
    /// <summary>Optional angular frequency (rad/s) of deterministic datalink multiplicative velocity scale-error oscillation; zero = no oscillation.</summary>
    public double DatalinkTrackVelocityScaleErrorOscillationRadPerS { get; init; }
    /// <summary>Optional angular frequency (rad/s) of deterministic active-seeker multiplicative velocity scale-error oscillation; zero = no oscillation.</summary>
    public double SeekerTrackVelocityScaleErrorOscillationRadPerS { get; init; }
    /// <summary>Optional per-axis velocity noise sigma (m/s) on the datalink/INS cue track velocity; zero = legacy noiseless cue velocity.</summary>
    public double DatalinkTrackVelocityNoiseMps { get; init; }
    /// <summary>Optional per-axis velocity noise sigma (m/s) on active-seeker track velocity; zero = legacy noiseless seeker track velocity.</summary>
    public double SeekerTrackVelocityNoiseMps { get; init; }
    /// <summary>Optional dimensionless datalink/INS cue velocity scale error: track velocity is multiplied by (1 + error); zero = legacy exact scale.</summary>
    public double DatalinkTrackVelocityScaleError { get; init; }
    /// <summary>Optional dimensionless active-seeker track velocity scale error: track velocity is multiplied by (1 + error); zero = legacy exact scale.</summary>
    public double SeekerTrackVelocityScaleError { get; init; }
    /// <summary>Optional linear growth rate (1/s) of the datalink/INS cue velocity scale error with elapsed flight time; zero = legacy constant scale error.</summary>
    public double DatalinkTrackVelocityScaleErrorRatePerS { get; init; }
    /// <summary>Optional linear growth rate (1/s) of the active-seeker track velocity scale error with elapsed flight time; zero = legacy constant scale error.</summary>
    public double SeekerTrackVelocityScaleErrorRatePerS { get; init; }
    /// <summary>Optional quadratic growth coefficient (1/s^2) of the datalink/INS cue velocity scale error with elapsed flight time; zero = legacy linear-only scale error.</summary>
    public double DatalinkTrackVelocityScaleErrorQuadraticPerS2 { get; init; }
    /// <summary>Optional cubic growth coefficient (1/s^3) of the datalink/INS cue velocity scale error with elapsed flight time; zero = legacy quadratic-and-lower scale error.</summary>
    public double DatalinkTrackVelocityScaleErrorCubicPerS3 { get; init; }
    /// <summary>Optional quartic growth coefficient (1/s^4) of the datalink/INS cue velocity scale error with elapsed flight time; zero = legacy cubic-and-lower scale error.</summary>
    public double DatalinkTrackVelocityScaleErrorQuarticPerS4 { get; init; }
    /// <summary>Optional quadratic growth coefficient (1/s^2) of the active-seeker track velocity scale error with elapsed flight time; zero = legacy linear-only scale error.</summary>
    public double SeekerTrackVelocityScaleErrorQuadraticPerS2 { get; init; }
    /// <summary>Optional cubic growth coefficient (1/s^3) of the active-seeker track velocity scale error with elapsed flight time; zero = legacy quadratic-and-lower scale error.</summary>
    public double SeekerTrackVelocityScaleErrorCubicPerS3 { get; init; }
    /// <summary>Optional quartic growth coefficient (1/s^4) of the active-seeker track velocity scale error with elapsed flight time; zero = legacy cubic-and-lower scale error.</summary>
    public double SeekerTrackVelocityScaleErrorQuarticPerS4 { get; init; }
    /// <summary>Optional per-axis sigma (m) of a perfectly correlated constant-per-shot random datalink cue position bias; zero = legacy no shot-correlated bias.</summary>
    public double DatalinkTrackCorrelatedBiasSigmaM { get; init; }
    /// <summary>Optional stationary per-axis sigma (m) of a colored (first-order autoregressive) datalink cue position noise process; zero = legacy no colored noise.</summary>
    public double DatalinkTrackColoredNoiseSigmaM { get; init; }
    /// <summary>Optional correlation time (s) of the colored datalink cue position noise process; finite positive, default 1 s (irrelevant when sigma is zero).</summary>
    public double DatalinkTrackColoredNoiseTauS { get; init; } = 1.0;
    /// <summary>Optional stationary per-axis sigma (m) of a colored (first-order autoregressive) active-seeker track position noise process; zero = legacy no seeker colored noise.</summary>
    public double SeekerTrackColoredNoiseSigmaM { get; init; }
    /// <summary>Optional correlation time (s) of the colored active-seeker track position noise process; finite positive, default 1 s (irrelevant when sigma is zero).</summary>
    public double SeekerTrackColoredNoiseTauS { get; init; } = 1.0;
    /// <summary>Optional per-axis sigma (m) of a perfectly correlated constant-per-shot random active-seeker track position bias; zero = legacy no shot-correlated seeker bias.</summary>
    public double SeekerTrackCorrelatedBiasSigmaM { get; init; }
    /// <summary>Optional per-axis sigma (m/s) of a perfectly correlated constant-per-shot random datalink cue velocity bias; zero = legacy no shot-correlated velocity bias.</summary>
    public double DatalinkTrackVelocityCorrelatedBiasSigmaMps { get; init; }
    /// <summary>Optional per-axis sigma (m/s) of a perfectly correlated constant-per-shot random active-seeker track velocity bias; zero = legacy no shot-correlated seeker velocity bias.</summary>
    public double SeekerTrackVelocityCorrelatedBiasSigmaMps { get; init; }
    /// <summary>Optional stationary per-axis sigma (m/s) of a colored (first-order autoregressive) datalink cue velocity noise process; zero = legacy no colored velocity noise.</summary>
    public double DatalinkTrackVelocityColoredNoiseSigmaMps { get; init; }
    /// <summary>Optional correlation time (s) of the colored datalink cue velocity noise process; finite positive, default 1 s (irrelevant when sigma is zero).</summary>
    public double DatalinkTrackVelocityColoredNoiseTauS { get; init; } = 1.0;
    /// <summary>Optional stationary per-axis sigma (m/s) of a colored (first-order autoregressive) active-seeker track velocity noise process; zero = legacy no colored seeker velocity noise.</summary>
    public double SeekerTrackVelocityColoredNoiseSigmaMps { get; init; }
    /// <summary>Optional correlation time (s) of the colored active-seeker track velocity noise process; finite positive, default 1 s (irrelevant when sigma is zero).</summary>
    public double SeekerTrackVelocityColoredNoiseTauS { get; init; } = 1.0;
    /// <summary>Optional evader reaction delay (s) before the target starts its lateral cold turn in R_ne flyouts; finite nonnegative, default 0 = legacy immediate turn.</summary>
    public double EvasionReactionDelayS { get; init; }
    /// <summary>Optional effective excess induced-drag deceleration (m/s^2 per squared lateral g) while the evader turns in R_ne flyouts; finite nonnegative, default 0 = legacy constant-speed turn.</summary>
    public double EvasionInducedDragBleedMps2PerG2 { get; init; }
}

public static class DlzBaker
{
    private const double GravityMps2 = 9.80665;
    private const int MinBracketSamples = 16;
    private const int MaxLinearBracketSamples = 128;
    private const int LogBracketSamples = 24;
    private const double TargetLinearProbeStepM = 1000.0;
    private const int MaxFlightSteps = 100_000;

    /// <summary>
    /// Evading-target guidance cue selection for an authored cue latency. When latency covers the
    /// whole elapsed flight the cue is held at the launch-time evader state (zero cue acceleration),
    /// matching RunShot's launch-state hold; otherwise finite latency uses instantaneous backward
    /// constant-acceleration extrapolation from the turning target.
    /// </summary>
    internal static (Vec3d PositionM, Vec3d VelocityMps, Vec3d AccelMps2) ComputeEvaderCue(
        double latencyS, double flightTimeS, Vec3d currentPos, Vec3d currentVel, Vec3d currentAccel,
        Vec3d initialPos, Vec3d initialVel)
    {
        double elapsedS = Math.Max(0.0, flightTimeS);
        if (latencyS >= elapsedS && latencyS > 0.0)
        {
            return (initialPos, initialVel, default);
        }

        double lagS = latencyS;
        if (lagS <= 0.0)
        {
            return (currentPos, currentVel, currentAccel);
        }

        var pos = new Vec3d(
            currentPos.X - (currentVel.X * lagS) + (currentAccel.X * 0.5 * lagS * lagS),
            currentPos.Y - (currentVel.Y * lagS) + (currentAccel.Y * 0.5 * lagS * lagS),
            currentPos.Z - (currentVel.Z * lagS) + (currentAccel.Z * 0.5 * lagS * lagS));
        var vel = new Vec3d(
            currentVel.X - (currentAccel.X * lagS),
            currentVel.Y - (currentAccel.Y * lagS),
            currentVel.Z - (currentAccel.Z * lagS));
        return (pos, vel, currentAccel);
    }

    /// <summary>
    /// Computes the clamped heading change (rad) for one evading-target tick toward cold (+X).
    /// Returns zero while elapsedS + 1e-12 &lt; reactionDelayS (target has not started reacting);
    /// otherwise returns the wrapped shortest signed heading error clamped to
    /// +/- maxTurnRateRadPerS*dtS.
    /// </summary>
    internal static double ComputeEvaderHeadingDelta(
        double headingRad,
        double maxTurnRateRadPerS,
        double dtS,
        double elapsedS,
        double reactionDelayS)
    {
        if (elapsedS + 1e-12 < reactionDelayS)
        {
            return 0.0;
        }

        double err = -headingRad;
        while (err > Math.PI)
        {
            err -= 2.0 * Math.PI;
        }

        while (err < -Math.PI)
        {
            err += 2.0 * Math.PI;
        }

        double maxDeltaH = maxTurnRateRadPerS * dtS;
        return Math.Clamp(err, -maxDeltaH, maxDeltaH);
    }

    /// <summary>
    /// Advances the evading target's speed by one tick of manoeuvre-induced drag bleed.
    /// The achieved lateral acceleration is speedMps * |headingDeltaRad| / dtS, its magnitude in
    /// lateral g is that acceleration divided by g0, and the deceleration is
    /// inducedDragBleedMps2PerG2 * (lateral g)^2. Speed is integrated explicitly over one tick and
    /// floored at zero. Zero coefficient, zero heading change (reaction delay or straight flight),
    /// nonpositive speed or nonpositive timestep leaves speed unchanged.
    /// </summary>
    internal static double ComputeEvaderNextSpeedMps(
        double speedMps,
        double headingDeltaRad,
        double dtS,
        double inducedDragBleedMps2PerG2)
    {
        if (inducedDragBleedMps2PerG2 <= 0.0 || headingDeltaRad == 0.0 || speedMps <= 0.0 || dtS <= 0.0)
        {
            return speedMps;
        }

        double lateralAccelMps2 = speedMps * Math.Abs(headingDeltaRad) / dtS;
        double lateralG = lateralAccelMps2 / GravityMps2;
        double nextSpeedMps = speedMps - (inducedDragBleedMps2PerG2 * lateralG * lateralG * dtS);
        return nextSpeedMps > 0.0 ? nextSpeedMps : 0.0;
    }

    private static readonly string[] RootKeys =
    [
        "launch_altitudes_m", "launch_machs", "target_altitudes_m", "target_machs", "target_aspects_rad",
        "min_range_m", "max_range_m", "search_steps", "max_flight_s", "dt", "evasion_accel_g", "warhead",
        "max_battery_s", "require_lethal_kill", "datalink_latency_s", "seeker_acquisition_range_m", "seeker_lock_time_s",
        "datalink_track_noise_m", "seeker_track_noise_m", "datalink_track_bias_m", "datalink_track_bias_rate_mps",
        "seeker_track_bias_m", "datalink_track_velocity_bias_mps", "seeker_track_velocity_bias_mps",
        "datalink_track_velocity_noise_mps", "seeker_track_velocity_noise_mps", "datalink_track_velocity_scale_error",
        "seeker_track_velocity_scale_error", "datalink_track_velocity_scale_error_rate_per_s",
        "seeker_track_velocity_scale_error_rate_per_s", "datalink_track_velocity_scale_error_quadratic_per_s2",
        "seeker_track_velocity_scale_error_quadratic_per_s2", "datalink_track_correlated_bias_sigma_m",
        "datalink_track_colored_noise_sigma_m", "datalink_track_colored_noise_tau_s",
        "seeker_track_colored_noise_sigma_m", "seeker_track_colored_noise_tau_s",
        "seeker_track_correlated_bias_sigma_m", "datalink_track_velocity_correlated_bias_sigma_mps",
        "seeker_track_velocity_correlated_bias_sigma_mps",
        "datalink_track_velocity_colored_noise_sigma_mps", "datalink_track_velocity_colored_noise_tau_s",
        "seeker_track_velocity_colored_noise_sigma_mps", "seeker_track_velocity_colored_noise_tau_s",
        "datalink_track_velocity_scale_error_cubic_per_s3", "seeker_track_velocity_scale_error_cubic_per_s3",
        "datalink_track_velocity_scale_error_quartic_per_s4", "seeker_track_velocity_scale_error_quartic_per_s4",
        "datalink_track_velocity_bias_decay_per_s", "seeker_track_velocity_bias_decay_per_s",
        "datalink_track_velocity_bias_oscillation_rad_per_s", "seeker_track_velocity_bias_oscillation_rad_per_s",
        "datalink_track_velocity_bias_oscillation_phase_rad", "seeker_track_velocity_bias_oscillation_phase_rad",
        "datalink_track_velocity_scale_error_oscillation_amplitude", "seeker_track_velocity_scale_error_oscillation_amplitude",
        "datalink_track_velocity_scale_error_oscillation_rad_per_s", "seeker_track_velocity_scale_error_oscillation_rad_per_s",
        "evasion_reaction_delay_s",
        "evasion_induced_drag_bleed_mps2_per_g2"
    ];

    private static readonly string[] WarheadKeys =
    [
        "arming_delay_s", "proximity_radius_m", "frag_cone_half_angle_rad",
        "frag_mass_kg", "lethal_energy_threshold_j", "target_radius_m"
    ];

    public static DlzGridConfig ParseGrid(string yamlSource)
    {
        ArgumentNullException.ThrowIfNull(yamlSource);
        ValidateYamlStructure(yamlSource);
        var yaml = new YamlStream();
        using var reader = new StringReader(yamlSource);
        yaml.Load(reader);
        if (yaml.Documents.Count != 1 || yaml.Documents[0].RootNode is not YamlMappingNode root)
        {
            throw new InvalidDataException("DLZ grid YAML must have a single mapping document.");
        }

        RejectUnknownKeys(root, RootKeys, "DLZ grid root");

        double[] launchAlts = ReadNumbers(root, "launch_altitudes_m");
        double[] launchMachs = ReadNumbers(root, "launch_machs");
        double[] targetAlts = ReadNumbers(root, "target_altitudes_m");
        double[] targetMachs = ReadNumbers(root, "target_machs");
        double[] targetAspects = ReadNumbers(root, "target_aspects_rad");

        double minRange = ReadNumber(root, "min_range_m");
        double maxRange = ReadNumber(root, "max_range_m");
        int searchSteps = ReadExactInt(root, "search_steps");
        double maxFlightS = ReadNumber(root, "max_flight_s");
        double dt = ReadNumber(root, "dt");
        double evasionG = ReadNumber(root, "evasion_accel_g");
        double maxBatteryS = ReadOptionalNumber(root, "max_battery_s") ?? double.PositiveInfinity;
        bool requireLethalKill = ReadOptionalBool(root, "require_lethal_kill") ?? false;
        double datalinkLatencyS = ReadOptionalNumber(root, "datalink_latency_s") ?? 0.0;
        double seekerAcquisitionRangeM = ReadOptionalNumber(root, "seeker_acquisition_range_m") ?? double.PositiveInfinity;
        double seekerLockTimeS = ReadOptionalNumber(root, "seeker_lock_time_s") ?? 0.0;
        double datalinkTrackNoiseM = ReadOptionalNumber(root, "datalink_track_noise_m") ?? 0.0;
        double seekerTrackNoiseM = ReadOptionalNumber(root, "seeker_track_noise_m") ?? 0.0;
        Vec3d datalinkTrackBiasM = ReadOptionalVector3(root, "datalink_track_bias_m") ?? default;
        Vec3d datalinkTrackBiasRateMps = ReadOptionalVector3(root, "datalink_track_bias_rate_mps") ?? default;
        Vec3d seekerTrackBiasM = ReadOptionalVector3(root, "seeker_track_bias_m") ?? default;
        Vec3d datalinkTrackVelocityBiasMps = ReadOptionalVector3(root, "datalink_track_velocity_bias_mps") ?? default;
        Vec3d seekerTrackVelocityBiasMps = ReadOptionalVector3(root, "seeker_track_velocity_bias_mps") ?? default;
        double datalinkTrackVelocityNoiseMps = ReadOptionalNumber(root, "datalink_track_velocity_noise_mps") ?? 0.0;
        double seekerTrackVelocityNoiseMps = ReadOptionalNumber(root, "seeker_track_velocity_noise_mps") ?? 0.0;
        double datalinkTrackVelocityScaleError = ReadOptionalNumber(root, "datalink_track_velocity_scale_error") ?? 0.0;
        double seekerTrackVelocityScaleError = ReadOptionalNumber(root, "seeker_track_velocity_scale_error") ?? 0.0;
        double datalinkTrackVelocityScaleErrorRatePerS = ReadOptionalNumber(root, "datalink_track_velocity_scale_error_rate_per_s") ?? 0.0;
        double seekerTrackVelocityScaleErrorRatePerS = ReadOptionalNumber(root, "seeker_track_velocity_scale_error_rate_per_s") ?? 0.0;
        double datalinkTrackVelocityScaleErrorQuadraticPerS2 = ReadOptionalNumber(root, "datalink_track_velocity_scale_error_quadratic_per_s2") ?? 0.0;
        double seekerTrackVelocityScaleErrorQuadraticPerS2 = ReadOptionalNumber(root, "seeker_track_velocity_scale_error_quadratic_per_s2") ?? 0.0;
        double datalinkTrackCorrelatedBiasSigmaM = ReadOptionalNumber(root, "datalink_track_correlated_bias_sigma_m") ?? 0.0;
        double datalinkTrackColoredNoiseSigmaM = ReadOptionalNumber(root, "datalink_track_colored_noise_sigma_m") ?? 0.0;
        double datalinkTrackColoredNoiseTauS = ReadOptionalNumber(root, "datalink_track_colored_noise_tau_s") ?? 1.0;
        double seekerTrackColoredNoiseSigmaM = ReadOptionalNumber(root, "seeker_track_colored_noise_sigma_m") ?? 0.0;
        double seekerTrackColoredNoiseTauS = ReadOptionalNumber(root, "seeker_track_colored_noise_tau_s") ?? 1.0;
        double seekerTrackCorrelatedBiasSigmaM = ReadOptionalNumber(root, "seeker_track_correlated_bias_sigma_m") ?? 0.0;
        double datalinkTrackVelocityCorrelatedBiasSigmaMps =
            ReadOptionalNumber(root, "datalink_track_velocity_correlated_bias_sigma_mps") ?? 0.0;
        double seekerTrackVelocityCorrelatedBiasSigmaMps =
            ReadOptionalNumber(root, "seeker_track_velocity_correlated_bias_sigma_mps") ?? 0.0;
        double datalinkTrackVelocityColoredNoiseSigmaMps =
            ReadOptionalNumber(root, "datalink_track_velocity_colored_noise_sigma_mps") ?? 0.0;
        double datalinkTrackVelocityColoredNoiseTauS =
            ReadOptionalNumber(root, "datalink_track_velocity_colored_noise_tau_s") ?? 1.0;
        double seekerTrackVelocityColoredNoiseSigmaMps =
            ReadOptionalNumber(root, "seeker_track_velocity_colored_noise_sigma_mps") ?? 0.0;
        double seekerTrackVelocityColoredNoiseTauS =
            ReadOptionalNumber(root, "seeker_track_velocity_colored_noise_tau_s") ?? 1.0;
        double datalinkTrackVelocityScaleErrorCubicPerS3 =
            ReadOptionalNumber(root, "datalink_track_velocity_scale_error_cubic_per_s3") ?? 0.0;
        double seekerTrackVelocityScaleErrorCubicPerS3 =
            ReadOptionalNumber(root, "seeker_track_velocity_scale_error_cubic_per_s3") ?? 0.0;
        double datalinkTrackVelocityScaleErrorQuarticPerS4 =
            ReadOptionalNumber(root, "datalink_track_velocity_scale_error_quartic_per_s4") ?? 0.0;
        double seekerTrackVelocityScaleErrorQuarticPerS4 =
            ReadOptionalNumber(root, "seeker_track_velocity_scale_error_quartic_per_s4") ?? 0.0;
        double datalinkTrackVelocityBiasDecayPerS =
            ReadOptionalNumber(root, "datalink_track_velocity_bias_decay_per_s") ?? 0.0;
        double seekerTrackVelocityBiasDecayPerS =
            ReadOptionalNumber(root, "seeker_track_velocity_bias_decay_per_s") ?? 0.0;
        double datalinkTrackVelocityBiasOscillationRadPerS =
            ReadOptionalNumber(root, "datalink_track_velocity_bias_oscillation_rad_per_s") ?? 0.0;
        double seekerTrackVelocityBiasOscillationRadPerS =
            ReadOptionalNumber(root, "seeker_track_velocity_bias_oscillation_rad_per_s") ?? 0.0;
        double datalinkTrackVelocityBiasOscillationPhaseRad =
            ReadOptionalNumber(root, "datalink_track_velocity_bias_oscillation_phase_rad") ?? 0.0;
        double seekerTrackVelocityBiasOscillationPhaseRad =
            ReadOptionalNumber(root, "seeker_track_velocity_bias_oscillation_phase_rad") ?? 0.0;
        double datalinkTrackVelocityScaleErrorOscillationAmplitude =
            ReadOptionalNumber(root, "datalink_track_velocity_scale_error_oscillation_amplitude") ?? 0.0;
        double seekerTrackVelocityScaleErrorOscillationAmplitude =
            ReadOptionalNumber(root, "seeker_track_velocity_scale_error_oscillation_amplitude") ?? 0.0;
        double datalinkTrackVelocityScaleErrorOscillationRadPerS =
            ReadOptionalNumber(root, "datalink_track_velocity_scale_error_oscillation_rad_per_s") ?? 0.0;
        double seekerTrackVelocityScaleErrorOscillationRadPerS =
            ReadOptionalNumber(root, "seeker_track_velocity_scale_error_oscillation_rad_per_s") ?? 0.0;
        double evasionReactionDelayS = ReadOptionalNumber(root, "evasion_reaction_delay_s") ?? 0.0;
        double evasionInducedDragBleedMps2PerG2 = ReadOptionalNumber(root, "evasion_induced_drag_bleed_mps2_per_g2") ?? 0.0;

        if (!root.Children.TryGetValue(new YamlScalarNode("warhead"), out YamlNode? warheadNode) ||
            warheadNode is not YamlMappingNode warheadMap)
        {
            throw new InvalidDataException("Missing 'warhead' mapping in DLZ grid YAML.");
        }

        RejectUnknownKeys(warheadMap, WarheadKeys, "warhead");

        var warhead = new WarheadParameters(
            ReadNumber(warheadMap, "arming_delay_s"),
            ReadNumber(warheadMap, "proximity_radius_m"),
            ReadNumber(warheadMap, "frag_cone_half_angle_rad"),
            ReadNumber(warheadMap, "frag_mass_kg"),
            ReadNumber(warheadMap, "lethal_energy_threshold_j"),
            ReadNumber(warheadMap, "target_radius_m"));

        var grid = new DlzGridConfig
        {
            LaunchAltitudesM = launchAlts,
            LaunchMachs = launchMachs,
            TargetAltitudesM = targetAlts,
            TargetMachs = targetMachs,
            TargetAspectsRad = targetAspects,
            MinRangeM = minRange,
            MaxRangeM = maxRange,
            SearchSteps = searchSteps,
            MaxFlightS = maxFlightS,
            Dt = dt,
            EvasionAccelG = evasionG,
            Warhead = warhead,
            MaxBatteryS = maxBatteryS,
            RequireLethalKill = requireLethalKill,
            DatalinkLatencyS = datalinkLatencyS,
            SeekerAcquisitionRangeM = seekerAcquisitionRangeM,
            SeekerLockTimeS = seekerLockTimeS,
            DatalinkTrackNoiseM = datalinkTrackNoiseM,
            SeekerTrackNoiseM = seekerTrackNoiseM,
            DatalinkTrackBiasM = datalinkTrackBiasM,
            DatalinkTrackBiasRateMps = datalinkTrackBiasRateMps,
            SeekerTrackBiasM = seekerTrackBiasM,
            DatalinkTrackVelocityBiasMps = datalinkTrackVelocityBiasMps,
            SeekerTrackVelocityBiasMps = seekerTrackVelocityBiasMps,
            DatalinkTrackVelocityBiasDecayPerS = datalinkTrackVelocityBiasDecayPerS,
            SeekerTrackVelocityBiasDecayPerS = seekerTrackVelocityBiasDecayPerS,
            DatalinkTrackVelocityBiasOscillationRadPerS = datalinkTrackVelocityBiasOscillationRadPerS,
            SeekerTrackVelocityBiasOscillationRadPerS = seekerTrackVelocityBiasOscillationRadPerS,
            DatalinkTrackVelocityBiasOscillationPhaseRad = datalinkTrackVelocityBiasOscillationPhaseRad,
            SeekerTrackVelocityBiasOscillationPhaseRad = seekerTrackVelocityBiasOscillationPhaseRad,
            DatalinkTrackVelocityScaleErrorOscillationAmplitude = datalinkTrackVelocityScaleErrorOscillationAmplitude,
            SeekerTrackVelocityScaleErrorOscillationAmplitude = seekerTrackVelocityScaleErrorOscillationAmplitude,
            DatalinkTrackVelocityScaleErrorOscillationRadPerS = datalinkTrackVelocityScaleErrorOscillationRadPerS,
            SeekerTrackVelocityScaleErrorOscillationRadPerS = seekerTrackVelocityScaleErrorOscillationRadPerS,
            DatalinkTrackVelocityNoiseMps = datalinkTrackVelocityNoiseMps,
            SeekerTrackVelocityNoiseMps = seekerTrackVelocityNoiseMps,
            DatalinkTrackVelocityScaleError = datalinkTrackVelocityScaleError,
            SeekerTrackVelocityScaleError = seekerTrackVelocityScaleError,
            DatalinkTrackVelocityScaleErrorRatePerS = datalinkTrackVelocityScaleErrorRatePerS,
            SeekerTrackVelocityScaleErrorRatePerS = seekerTrackVelocityScaleErrorRatePerS,
            DatalinkTrackVelocityScaleErrorQuadraticPerS2 = datalinkTrackVelocityScaleErrorQuadraticPerS2,
            SeekerTrackVelocityScaleErrorQuadraticPerS2 = seekerTrackVelocityScaleErrorQuadraticPerS2,
            DatalinkTrackVelocityScaleErrorCubicPerS3 = datalinkTrackVelocityScaleErrorCubicPerS3,
            SeekerTrackVelocityScaleErrorCubicPerS3 = seekerTrackVelocityScaleErrorCubicPerS3,
            DatalinkTrackVelocityScaleErrorQuarticPerS4 = datalinkTrackVelocityScaleErrorQuarticPerS4,
            SeekerTrackVelocityScaleErrorQuarticPerS4 = seekerTrackVelocityScaleErrorQuarticPerS4,
            DatalinkTrackCorrelatedBiasSigmaM = datalinkTrackCorrelatedBiasSigmaM,
            DatalinkTrackColoredNoiseSigmaM = datalinkTrackColoredNoiseSigmaM,
            DatalinkTrackColoredNoiseTauS = datalinkTrackColoredNoiseTauS,
            SeekerTrackColoredNoiseSigmaM = seekerTrackColoredNoiseSigmaM,
            SeekerTrackColoredNoiseTauS = seekerTrackColoredNoiseTauS,
            SeekerTrackCorrelatedBiasSigmaM = seekerTrackCorrelatedBiasSigmaM,
            DatalinkTrackVelocityCorrelatedBiasSigmaMps = datalinkTrackVelocityCorrelatedBiasSigmaMps,
            SeekerTrackVelocityCorrelatedBiasSigmaMps = seekerTrackVelocityCorrelatedBiasSigmaMps,
            DatalinkTrackVelocityColoredNoiseSigmaMps = datalinkTrackVelocityColoredNoiseSigmaMps,
            DatalinkTrackVelocityColoredNoiseTauS = datalinkTrackVelocityColoredNoiseTauS,
            SeekerTrackVelocityColoredNoiseSigmaMps = seekerTrackVelocityColoredNoiseSigmaMps,
            SeekerTrackVelocityColoredNoiseTauS = seekerTrackVelocityColoredNoiseTauS,
            EvasionReactionDelayS = evasionReactionDelayS,
            EvasionInducedDragBleedMps2PerG2 = evasionInducedDragBleedMps2PerG2
        };

        try
        {
            ValidateGrid(grid);
        }
        catch (ArgumentException ex)
        {
            throw new InvalidDataException(ex.Message, ex);
        }

        return grid;
    }

    public static byte[] Bake(
        SimDefSet assets,
        string ordnanceKey,
        string atmosphereKey,
        DlzGridConfig grid,
        bool parallel = true)
    {
        ArgumentNullException.ThrowIfNull(assets);
        ArgumentNullException.ThrowIfNull(grid);
        ValidateGrid(grid);

        string ordKey = SimDef.NormalizePackPath(ordnanceKey);
        string airKey = SimDef.NormalizePackPath(atmosphereKey);
        if (!assets.Ordnances.TryGetValue(ordKey, out OrdnanceDefinition? ord) || ord.Guidance is null)
        {
            throw new ArgumentException("DLZ baking requires a guided ordnance asset in the pack set.", nameof(ordnanceKey));
        }

        if (!assets.Atmospheres.TryGetValue(airKey, out AtmosphereService? atmosphere))
        {
            throw new ArgumentException("DLZ baking requires the specified atmosphere in the pack set.", nameof(atmosphereKey));
        }

        int n0 = grid.LaunchAltitudesM.Length;
        int n1 = grid.LaunchMachs.Length;
        int n2 = grid.TargetAltitudesM.Length;
        int n3 = grid.TargetMachs.Length;
        int n4 = grid.TargetAspectsRad.Length;
        int s3;
        int s2;
        int s1;
        int s0;
        int totalCells;
        checked
        {
            s3 = n4;
            s2 = n3 * s3;
            s1 = n2 * s2;
            s0 = n1 * s1;
            totalCells = n0 * s0;
        }

        var cells = new DlzRangeBracket[totalCells];
        double exactSteps = Math.Ceiling(grid.MaxFlightS / grid.Dt);
        int maxSteps = Math.Max(1, checked((int)exactSteps));

        void ComputeSlot(int flat)
        {
            int i0 = flat / s0;
            int rem0 = flat - i0 * s0;
            int i1 = rem0 / s1;
            int rem1 = rem0 - i1 * s1;
            int i2 = rem1 / s2;
            int rem2 = rem1 - i2 * s2;
            int i3 = rem2 / s3;
            int i4 = rem2 - i3 * s3;

            cells[flat] = BakeCell(
                assets, ordKey, airKey, atmosphere, grid,
                grid.LaunchAltitudesM[i0], grid.LaunchMachs[i1],
                grid.TargetAltitudesM[i2], grid.TargetMachs[i3], grid.TargetAspectsRad[i4],
                maxSteps, (ulong)(flat + 1));
        }

        if (parallel)
        {
            Parallel.For(0, totalCells, ComputeSlot);
        }
        else
        {
            for (int i = 0; i < totalCells; i++)
            {
                ComputeSlot(i);
            }
        }

        var table = new DlzTable(
            grid.LaunchAltitudesM,
            grid.LaunchMachs,
            grid.TargetAltitudesM,
            grid.TargetMachs,
            grid.TargetAspectsRad,
            cells);

        return EncodeDlzPack(table);
    }

    private static void ValidateGrid(DlzGridConfig grid)
    {
        ValidateAxis(grid.LaunchAltitudesM, nameof(grid.LaunchAltitudesM), double.NegativeInfinity, double.PositiveInfinity);
        ValidateAxis(grid.LaunchMachs, nameof(grid.LaunchMachs), 0.0, double.PositiveInfinity);
        ValidateAxis(grid.TargetAltitudesM, nameof(grid.TargetAltitudesM), double.NegativeInfinity, double.PositiveInfinity);
        ValidateAxis(grid.TargetMachs, nameof(grid.TargetMachs), 0.0, double.PositiveInfinity);
        ValidateAxis(grid.TargetAspectsRad, nameof(grid.TargetAspectsRad), 0.0, Math.PI);

        long totalCells;
        try
        {
            totalCells = checked((long)grid.LaunchAltitudesM.Length *
                                 grid.LaunchMachs.Length *
                                 grid.TargetAltitudesM.Length *
                                 grid.TargetMachs.Length *
                                 grid.TargetAspectsRad.Length);
        }
        catch (OverflowException ex)
        {
            throw new ArgumentException("DLZ grid cell count overflows supported bounds.", nameof(grid), ex);
        }

        if (totalCells > DlzTable.MaxCells)
        {
            throw new ArgumentOutOfRangeException(nameof(grid), $"DLZ grid cell count {totalCells} exceeds maximum {DlzTable.MaxCells}.");
        }

        if (!double.IsFinite(grid.MinRangeM) || grid.MinRangeM < 0 ||
            !double.IsFinite(grid.MaxRangeM) || grid.MaxRangeM <= grid.MinRangeM ||
            grid.SearchSteps < 1 || grid.SearchSteps > 32 ||
            !double.IsFinite(grid.MaxFlightS) || grid.MaxFlightS <= 0 ||
            !double.IsFinite(grid.Dt) || grid.Dt <= 0 ||
            !double.IsFinite(grid.EvasionAccelG) || grid.EvasionAccelG < 0 ||
            double.IsNaN(grid.MaxBatteryS) || grid.MaxBatteryS <= 0.0 ||
            !double.IsFinite(grid.DatalinkLatencyS) || grid.DatalinkLatencyS < 0.0 ||
            double.IsNaN(grid.SeekerAcquisitionRangeM) || grid.SeekerAcquisitionRangeM <= 0.0 ||
            !double.IsFinite(grid.SeekerLockTimeS) || grid.SeekerLockTimeS < 0.0 ||
            !double.IsFinite(grid.DatalinkTrackNoiseM) || grid.DatalinkTrackNoiseM < 0.0 ||
            !double.IsFinite(grid.SeekerTrackNoiseM) || grid.SeekerTrackNoiseM < 0.0 ||
            !double.IsFinite(grid.DatalinkTrackBiasM.X) || !double.IsFinite(grid.DatalinkTrackBiasM.Y) || !double.IsFinite(grid.DatalinkTrackBiasM.Z) ||
            !double.IsFinite(grid.DatalinkTrackBiasRateMps.X) || !double.IsFinite(grid.DatalinkTrackBiasRateMps.Y) || !double.IsFinite(grid.DatalinkTrackBiasRateMps.Z) ||
            !double.IsFinite(grid.SeekerTrackBiasM.X) || !double.IsFinite(grid.SeekerTrackBiasM.Y) || !double.IsFinite(grid.SeekerTrackBiasM.Z) ||
            !double.IsFinite(grid.DatalinkTrackVelocityBiasMps.X) || !double.IsFinite(grid.DatalinkTrackVelocityBiasMps.Y) || !double.IsFinite(grid.DatalinkTrackVelocityBiasMps.Z) ||
            !double.IsFinite(grid.SeekerTrackVelocityBiasMps.X) || !double.IsFinite(grid.SeekerTrackVelocityBiasMps.Y) || !double.IsFinite(grid.SeekerTrackVelocityBiasMps.Z) ||
            !double.IsFinite(grid.DatalinkTrackVelocityNoiseMps) || grid.DatalinkTrackVelocityNoiseMps < 0.0 ||
            !double.IsFinite(grid.SeekerTrackVelocityNoiseMps) || grid.SeekerTrackVelocityNoiseMps < 0.0 ||
            !double.IsFinite(grid.DatalinkTrackVelocityScaleError) || grid.DatalinkTrackVelocityScaleError <= -1.0 ||
            !double.IsFinite(grid.SeekerTrackVelocityScaleError) || grid.SeekerTrackVelocityScaleError <= -1.0 ||
            !double.IsFinite(grid.DatalinkTrackVelocityScaleErrorRatePerS) || grid.DatalinkTrackVelocityScaleErrorRatePerS < 0.0 ||
            !double.IsFinite(grid.SeekerTrackVelocityScaleErrorRatePerS) || grid.SeekerTrackVelocityScaleErrorRatePerS < 0.0 ||
            !double.IsFinite(grid.DatalinkTrackVelocityScaleErrorQuadraticPerS2) || grid.DatalinkTrackVelocityScaleErrorQuadraticPerS2 < 0.0 ||
            !double.IsFinite(grid.SeekerTrackVelocityScaleErrorQuadraticPerS2) || grid.SeekerTrackVelocityScaleErrorQuadraticPerS2 < 0.0 ||
            !double.IsFinite(grid.DatalinkTrackVelocityScaleErrorCubicPerS3) || grid.DatalinkTrackVelocityScaleErrorCubicPerS3 < 0.0 ||
            !double.IsFinite(grid.SeekerTrackVelocityScaleErrorCubicPerS3) || grid.SeekerTrackVelocityScaleErrorCubicPerS3 < 0.0 ||
            !double.IsFinite(grid.DatalinkTrackVelocityScaleErrorQuarticPerS4) || grid.DatalinkTrackVelocityScaleErrorQuarticPerS4 < 0.0 ||
            !double.IsFinite(grid.SeekerTrackVelocityScaleErrorQuarticPerS4) || grid.SeekerTrackVelocityScaleErrorQuarticPerS4 < 0.0 ||
            !double.IsFinite(grid.DatalinkTrackVelocityBiasDecayPerS) || grid.DatalinkTrackVelocityBiasDecayPerS < 0.0 ||
            !double.IsFinite(grid.SeekerTrackVelocityBiasDecayPerS) || grid.SeekerTrackVelocityBiasDecayPerS < 0.0 ||
            !double.IsFinite(grid.DatalinkTrackVelocityBiasOscillationRadPerS) || grid.DatalinkTrackVelocityBiasOscillationRadPerS < 0.0 ||
            !double.IsFinite(grid.SeekerTrackVelocityBiasOscillationRadPerS) || grid.SeekerTrackVelocityBiasOscillationRadPerS < 0.0 ||
            !double.IsFinite(grid.DatalinkTrackVelocityBiasOscillationPhaseRad) ||
            !double.IsFinite(grid.SeekerTrackVelocityBiasOscillationPhaseRad) ||
            !double.IsFinite(grid.DatalinkTrackVelocityScaleErrorOscillationAmplitude) || grid.DatalinkTrackVelocityScaleErrorOscillationAmplitude < 0.0 || grid.DatalinkTrackVelocityScaleErrorOscillationAmplitude > 1.0 ||
            !double.IsFinite(grid.SeekerTrackVelocityScaleErrorOscillationAmplitude) || grid.SeekerTrackVelocityScaleErrorOscillationAmplitude < 0.0 || grid.SeekerTrackVelocityScaleErrorOscillationAmplitude > 1.0 ||
            !double.IsFinite(grid.DatalinkTrackVelocityScaleErrorOscillationRadPerS) || grid.DatalinkTrackVelocityScaleErrorOscillationRadPerS < 0.0 ||
            !double.IsFinite(grid.SeekerTrackVelocityScaleErrorOscillationRadPerS) || grid.SeekerTrackVelocityScaleErrorOscillationRadPerS < 0.0 ||
            !double.IsFinite(grid.DatalinkTrackCorrelatedBiasSigmaM) || grid.DatalinkTrackCorrelatedBiasSigmaM < 0.0 ||
            !double.IsFinite(grid.DatalinkTrackColoredNoiseSigmaM) || grid.DatalinkTrackColoredNoiseSigmaM < 0.0 ||
            !double.IsFinite(grid.DatalinkTrackColoredNoiseTauS) || grid.DatalinkTrackColoredNoiseTauS <= 0.0 ||
            !double.IsFinite(grid.SeekerTrackColoredNoiseSigmaM) || grid.SeekerTrackColoredNoiseSigmaM < 0.0 ||
            !double.IsFinite(grid.SeekerTrackColoredNoiseTauS) || grid.SeekerTrackColoredNoiseTauS <= 0.0 ||
            !double.IsFinite(grid.SeekerTrackCorrelatedBiasSigmaM) || grid.SeekerTrackCorrelatedBiasSigmaM < 0.0 ||
            !double.IsFinite(grid.DatalinkTrackVelocityCorrelatedBiasSigmaMps) || grid.DatalinkTrackVelocityCorrelatedBiasSigmaMps < 0.0 ||
            !double.IsFinite(grid.SeekerTrackVelocityCorrelatedBiasSigmaMps) || grid.SeekerTrackVelocityCorrelatedBiasSigmaMps < 0.0 ||
            !double.IsFinite(grid.DatalinkTrackVelocityColoredNoiseSigmaMps) || grid.DatalinkTrackVelocityColoredNoiseSigmaMps < 0.0 ||
            !double.IsFinite(grid.DatalinkTrackVelocityColoredNoiseTauS) || grid.DatalinkTrackVelocityColoredNoiseTauS <= 0.0 ||
            !double.IsFinite(grid.SeekerTrackVelocityColoredNoiseSigmaMps) || grid.SeekerTrackVelocityColoredNoiseSigmaMps < 0.0 ||
            !double.IsFinite(grid.SeekerTrackVelocityColoredNoiseTauS) || grid.SeekerTrackVelocityColoredNoiseTauS <= 0.0 ||
            !double.IsFinite(grid.EvasionReactionDelayS) || grid.EvasionReactionDelayS < 0.0 ||
            !double.IsFinite(grid.EvasionInducedDragBleedMps2PerG2) || grid.EvasionInducedDragBleedMps2PerG2 < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(grid), "Invalid DLZ grid search parameters.");
        }

        double stepCount = Math.Ceiling(grid.MaxFlightS / grid.Dt);
        if (!double.IsFinite(stepCount) || stepCount > MaxFlightSteps)
        {
            throw new ArgumentOutOfRangeException(nameof(grid), $"DLZ flyout step count {stepCount} exceeds maximum {MaxFlightSteps}.");
        }

        WarheadParameters w = grid.Warhead;
        if (!double.IsFinite(w.ArmingDelayS) || w.ArmingDelayS < 0 ||
            !double.IsFinite(w.ProximityRadiusM) || w.ProximityRadiusM < 0 ||
            !double.IsFinite(w.FragConeHalfAngleRad) || w.FragConeHalfAngleRad <= 0 || w.FragConeHalfAngleRad > Math.PI * 0.5 ||
            !double.IsFinite(w.FragMassKg) || w.FragMassKg < 0 ||
            !double.IsFinite(w.LethalEnergyThresholdJ) || w.LethalEnergyThresholdJ <= 0 ||
            !double.IsFinite(w.TargetRadiusM) || w.TargetRadiusM <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(grid), "Invalid DLZ warhead parameters (proximity radius and fragment mass must be finite and nonnegative; zero denotes contact-fuzed or kinetic hit-to-kill warheads).");
        }
    }

    private static void ValidateAxis(double[] axis, string name, double minAllowed, double maxAllowed)
    {
        if (axis is null || axis.Length < 2)
        {
            throw new ArgumentException("DLZ axis requires at least two breakpoints.", name);
        }

        double previous = double.NegativeInfinity;
        for (int i = 0; i < axis.Length; i++)
        {
            double v = axis[i];
            if (!double.IsFinite(v) || v < minAllowed || v > maxAllowed || v <= previous)
            {
                throw new ArgumentException("DLZ axis values must be finite, within bounds, and strictly increasing.", name);
            }

            previous = v;
        }
    }

    private static DlzRangeBracket BakeCell(
        SimDefSet assets,
        string ordKey,
        string airKey,
        AtmosphereService atmosphere,
        DlzGridConfig grid,
        double launchAltM,
        double launchMach,
        double targetAltM,
        double targetMach,
        double targetAspectRad,
        int maxSteps,
        ulong cellSeed)
    {
        double launchCs = atmosphere.Sample(new Vec3d(0, 0, launchAltM), 0.0).SpeedOfSoundMps;
        double targetCs = atmosphere.Sample(new Vec3d(0, 0, targetAltM), 0.0).SpeedOfSoundMps;
        double launchSpeed = launchMach * launchCs;
        double targetSpeed = targetMach * targetCs;

        // Aspect: 0 = head-on (-X), pi/2 = beam (+Y), pi = tail-chase (+X).
        (double sinAspect, double cosAspect) = Math.SinCos(targetAspectRad);
        var nominalTargetVel = new Vec3d(-targetSpeed * cosAspect, targetSpeed * sinAspect, 0.0);

        bool TryHit(double slantRangeM, bool evading)
        {
            double dz = targetAltM - launchAltM;
            double horiz = slantRangeM * slantRangeM - dz * dz;
            if (horiz < 0)
            {
                return false;
            }

            double dx = Math.Sqrt(horiz);
            var targetPos = new Vec3d(dx, 0.0, targetAltM);
            var initial = new OrdnanceState(
                new Vec3d(0.0, 0.0, launchAltM),
                new Vec3d(launchSpeed, 0.0, 0.0),
                new Quatd(0.0, 0.0, 0.0, 1.0),
                default,
                0.0);
            SimWorld world = SimWorld.CreateOrdnance(grid.Dt, cellSeed, 4, 8, assets, ordKey, airKey, in initial);
            var rng = Xoroshiro128Plus.FromSeed(cellSeed);
            WarheadParameters warhead = grid.Warhead;
            int effectiveMaxSteps = maxSteps;
            if (!double.IsPositiveInfinity(grid.MaxBatteryS))
            {
                double batteryStepLimit = Math.Floor((grid.MaxBatteryS / grid.Dt) + 1e-9);
                effectiveMaxSteps = !double.IsFinite(batteryStepLimit) || batteryStepLimit >= maxSteps
                    ? maxSteps
                    : Math.Max(0, (int)batteryStepLimit);
            }

            if (effectiveMaxSteps == 0)
            {
                return false;
            }

            bool CountsAsHit(in LethalityOutcome outcome) =>
                outcome.Detonated &&
                (!grid.RequireLethalKill || (outcome.Kills & SubsystemKills.AirframeDestroyed) != 0);

            if (!evading)
            {
                LethalityOutcome outcome = TerminalLethality.RunShot(
                    ref world, in warhead, targetPos, nominalTargetVel, default, effectiveMaxSteps, ref rng,
                    failureReplayStream: null, trackLatencyS: grid.DatalinkLatencyS,
                    seekerAcquisitionRangeM: grid.SeekerAcquisitionRangeM,
                    seekerLockTimeS: grid.SeekerLockTimeS,
                    datalinkTrackNoiseM: grid.DatalinkTrackNoiseM,
                    seekerTrackNoiseM: grid.SeekerTrackNoiseM,
                    datalinkTrackBiasM: grid.DatalinkTrackBiasM,
                    datalinkTrackBiasRateMps: grid.DatalinkTrackBiasRateMps,
                    seekerTrackBiasM: grid.SeekerTrackBiasM,
                    datalinkTrackVelocityBiasMps: grid.DatalinkTrackVelocityBiasMps,
                    seekerTrackVelocityBiasMps: grid.SeekerTrackVelocityBiasMps,
                    datalinkTrackVelocityNoiseMps: grid.DatalinkTrackVelocityNoiseMps,
                    seekerTrackVelocityNoiseMps: grid.SeekerTrackVelocityNoiseMps,
                    datalinkTrackVelocityScaleError: grid.DatalinkTrackVelocityScaleError,
                    seekerTrackVelocityScaleError: grid.SeekerTrackVelocityScaleError,
                    datalinkTrackVelocityScaleErrorRatePerS: grid.DatalinkTrackVelocityScaleErrorRatePerS,
                    seekerTrackVelocityScaleErrorRatePerS: grid.SeekerTrackVelocityScaleErrorRatePerS,
                    datalinkTrackVelocityScaleErrorQuadraticPerS2: grid.DatalinkTrackVelocityScaleErrorQuadraticPerS2,
                    seekerTrackVelocityScaleErrorQuadraticPerS2: grid.SeekerTrackVelocityScaleErrorQuadraticPerS2,
                    datalinkTrackCorrelatedBiasSigmaM: grid.DatalinkTrackCorrelatedBiasSigmaM,
                    datalinkTrackColoredNoiseSigmaM: grid.DatalinkTrackColoredNoiseSigmaM,
                    datalinkTrackColoredNoiseTauS: grid.DatalinkTrackColoredNoiseTauS,
                    seekerTrackColoredNoiseSigmaM: grid.SeekerTrackColoredNoiseSigmaM,
                    seekerTrackColoredNoiseTauS: grid.SeekerTrackColoredNoiseTauS,
                    seekerTrackCorrelatedBiasSigmaM: grid.SeekerTrackCorrelatedBiasSigmaM,
                    datalinkTrackVelocityCorrelatedBiasSigmaMps: grid.DatalinkTrackVelocityCorrelatedBiasSigmaMps,
                    seekerTrackVelocityCorrelatedBiasSigmaMps: grid.SeekerTrackVelocityCorrelatedBiasSigmaMps,
                    datalinkTrackVelocityColoredNoiseSigmaMps: grid.DatalinkTrackVelocityColoredNoiseSigmaMps,
                    datalinkTrackVelocityColoredNoiseTauS: grid.DatalinkTrackVelocityColoredNoiseTauS,
                    seekerTrackVelocityColoredNoiseSigmaMps: grid.SeekerTrackVelocityColoredNoiseSigmaMps,
                    seekerTrackVelocityColoredNoiseTauS: grid.SeekerTrackVelocityColoredNoiseTauS,
                    datalinkTrackVelocityScaleErrorCubicPerS3: grid.DatalinkTrackVelocityScaleErrorCubicPerS3,
                    seekerTrackVelocityScaleErrorCubicPerS3: grid.SeekerTrackVelocityScaleErrorCubicPerS3,
                    datalinkTrackVelocityScaleErrorQuarticPerS4: grid.DatalinkTrackVelocityScaleErrorQuarticPerS4,
                    seekerTrackVelocityScaleErrorQuarticPerS4: grid.SeekerTrackVelocityScaleErrorQuarticPerS4,
                    datalinkTrackVelocityBiasDecayPerS: grid.DatalinkTrackVelocityBiasDecayPerS,
                    seekerTrackVelocityBiasDecayPerS: grid.SeekerTrackVelocityBiasDecayPerS,
                    datalinkTrackVelocityBiasOscillationRadPerS: grid.DatalinkTrackVelocityBiasOscillationRadPerS,
                    seekerTrackVelocityBiasOscillationRadPerS: grid.SeekerTrackVelocityBiasOscillationRadPerS,
                    datalinkTrackVelocityBiasOscillationPhaseRad: grid.DatalinkTrackVelocityBiasOscillationPhaseRad,
                    seekerTrackVelocityBiasOscillationPhaseRad: grid.SeekerTrackVelocityBiasOscillationPhaseRad,
                    datalinkTrackVelocityScaleErrorOscillationAmplitude: grid.DatalinkTrackVelocityScaleErrorOscillationAmplitude,
                    seekerTrackVelocityScaleErrorOscillationAmplitude: grid.SeekerTrackVelocityScaleErrorOscillationAmplitude,
                    datalinkTrackVelocityScaleErrorOscillationRadPerS: grid.DatalinkTrackVelocityScaleErrorOscillationRadPerS,
                    seekerTrackVelocityScaleErrorOscillationRadPerS: grid.SeekerTrackVelocityScaleErrorOscillationRadPerS);
                return CountsAsHit(in outcome);
            }

            // Evading target starts with its true aspect velocity and turns toward cold (+X); optional
            // manoeuvre-induced drag bleed reduces its speed while it is actually turning.
            double dt = grid.Dt;
            double maxTurnAccel = grid.EvasionAccelG * GravityMps2;
            double headingRad = Math.Atan2(nominalTargetVel.Y, nominalTargetVel.X);
            double speed = targetSpeed;
            Vec3d initialEvaderPos = targetPos;
            Vec3d initialEvaderVel = nominalTargetVel;
            double evaderSeekerLockElapsedS = 0.0;
            Vec3d datalinkCorrelatedBiasM = TerminalLethality.DrawDatalinkTrackCorrelatedBias(
                grid.DatalinkTrackCorrelatedBiasSigmaM, ref rng);
            Vec3d datalinkCorrelatedVelocityBiasMps = TerminalLethality.DrawDatalinkTrackVelocityCorrelatedBias(
                grid.DatalinkTrackVelocityCorrelatedBiasSigmaMps, ref rng);
            Vec3d datalinkColoredNoiseM = default;
            bool datalinkColoredFirst = true;
            Vec3d datalinkVelocityColoredNoiseMps = default;
            bool datalinkVelocityColoredFirst = true;
            Vec3d seekerColoredNoiseM = default;
            bool seekerColoredFirst = true;
            Vec3d seekerVelocityColoredNoiseMps = default;
            bool seekerVelocityColoredFirst = true;
            Vec3d seekerCorrelatedBiasM = default;
            bool seekerCorrelatedDrawn = false;
            Vec3d seekerCorrelatedVelocityBiasMps = default;
            bool seekerCorrelatedVelocityDrawn = false;

            for (int step = 0; step < effectiveMaxSteps; step++)
            {
                if (grid.DatalinkTrackColoredNoiseSigmaM > 0.0)
                {
                    datalinkColoredNoiseM = datalinkColoredFirst
                        ? TerminalLethality.DrawDatalinkTrackCorrelatedBias(grid.DatalinkTrackColoredNoiseSigmaM, ref rng)
                        : TerminalLethality.AdvanceDatalinkTrackColoredNoise(
                            datalinkColoredNoiseM,
                            grid.DatalinkTrackColoredNoiseSigmaM,
                            grid.DatalinkTrackColoredNoiseTauS,
                            dt,
                            ref rng);
                    datalinkColoredFirst = false;
                }

                if (grid.DatalinkTrackVelocityColoredNoiseSigmaMps > 0.0)
                {
                    datalinkVelocityColoredNoiseMps = datalinkVelocityColoredFirst
                        ? TerminalLethality.DrawDatalinkTrackVelocityCorrelatedBias(
                            grid.DatalinkTrackVelocityColoredNoiseSigmaMps, ref rng)
                        : TerminalLethality.AdvanceDatalinkTrackVelocityColoredNoise(
                            datalinkVelocityColoredNoiseMps,
                            grid.DatalinkTrackVelocityColoredNoiseSigmaMps,
                            grid.DatalinkTrackVelocityColoredNoiseTauS,
                            dt,
                            ref rng);
                    datalinkVelocityColoredFirst = false;
                }

                (double sinH, double cosH) = Math.SinCos(headingRad);
                var vel = new Vec3d(speed * cosH, speed * sinH, 0.0);

                // The evader turns toward cold (+X, heading = 0) only once its reaction delay
                // has elapsed; during the delay the heading, velocity and speed stay constant.
                double elapsedS = step * dt;
                double turnRateMax = speed > 1.0 ? maxTurnAccel / speed : 0.0;
                double deltaH = ComputeEvaderHeadingDelta(
                    headingRad, turnRateMax, dt, elapsedS, grid.EvasionReactionDelayS);
                double nextSpeed = ComputeEvaderNextSpeedMps(
                    speed, deltaH, dt, grid.EvasionInducedDragBleedMps2PerG2);
                double nextHeading = headingRad + deltaH;
                (double sinN, double cosN) = Math.SinCos(nextHeading);
                var nextVel = new Vec3d(nextSpeed * cosN, nextSpeed * sinN, 0.0);
                var accel = new Vec3d((nextVel.X - vel.X) / dt, (nextVel.Y - vel.Y) / dt, 0.0);

                OrdnanceState wBefore = world.OrdnanceState;
                Vec3d tStart = targetPos;
                double flightTimeBefore = Math.Max(0.0, wBefore.FlightTimeS);
                double rangeToTargetM = Math.Sqrt(
                    ((tStart.X - wBefore.PositionM.X) * (tStart.X - wBefore.PositionM.X)) +
                    ((tStart.Y - wBefore.PositionM.Y) * (tStart.Y - wBefore.PositionM.Y)) +
                    ((tStart.Z - wBefore.PositionM.Z) * (tStart.Z - wBefore.PositionM.Z)));
                bool seekerTrack = TerminalLethality.AdvanceSeekerLock(
                    rangeToTargetM, grid.SeekerAcquisitionRangeM, grid.SeekerLockTimeS, dt, ref evaderSeekerLockElapsedS);
                (Vec3d trackPos, Vec3d trackVel, Vec3d trackAccel) = seekerTrack
                    ? (tStart, vel, accel)
                    : ComputeEvaderCue(
                        grid.DatalinkLatencyS, flightTimeBefore, tStart, vel, accel, initialEvaderPos, initialEvaderVel);
                if (seekerTrack)
                {
                    TerminalLethality.ApplySeekerTrackBias(ref trackPos, grid.SeekerTrackBiasM);
                    if (grid.SeekerTrackCorrelatedBiasSigmaM > 0.0)
                    {
                        if (!seekerCorrelatedDrawn)
                        {
                            seekerCorrelatedBiasM = TerminalLethality.DrawSeekerTrackCorrelatedBias(
                                grid.SeekerTrackCorrelatedBiasSigmaM, ref rng);
                            seekerCorrelatedDrawn = true;
                        }

                        TerminalLethality.ApplySeekerTrackBias(ref trackPos, seekerCorrelatedBiasM);
                    }

                    if (grid.SeekerTrackColoredNoiseSigmaM > 0.0)
                    {
                        seekerColoredNoiseM = seekerColoredFirst
                            ? TerminalLethality.DrawDatalinkTrackCorrelatedBias(grid.SeekerTrackColoredNoiseSigmaM, ref rng)
                            : TerminalLethality.AdvanceSeekerTrackColoredNoise(
                                seekerColoredNoiseM,
                                grid.SeekerTrackColoredNoiseSigmaM,
                                grid.SeekerTrackColoredNoiseTauS,
                                dt,
                                ref rng);
                        seekerColoredFirst = false;
                        TerminalLethality.ApplySeekerTrackBias(ref trackPos, seekerColoredNoiseM);
                    }
                    TerminalLethality.ApplySeekerTrackNoise(ref trackPos, grid.SeekerTrackNoiseM, ref rng);
                    TerminalLethality.ApplySeekerTrackVelocityScaleError(
                        ref trackVel,
                        grid.SeekerTrackVelocityScaleError,
                        grid.SeekerTrackVelocityScaleErrorRatePerS,
                        flightTimeBefore,
                        grid.SeekerTrackVelocityScaleErrorQuadraticPerS2,
                        grid.SeekerTrackVelocityScaleErrorCubicPerS3,
                        grid.SeekerTrackVelocityScaleErrorQuarticPerS4,
                        grid.SeekerTrackVelocityScaleErrorOscillationAmplitude,
                        grid.SeekerTrackVelocityScaleErrorOscillationRadPerS);
                    TerminalLethality.ApplySeekerTrackVelocityBiasWithDecay(
                        ref trackVel, grid.SeekerTrackVelocityBiasMps, grid.SeekerTrackVelocityBiasDecayPerS, flightTimeBefore,
                        grid.SeekerTrackVelocityBiasOscillationRadPerS, grid.SeekerTrackVelocityBiasOscillationPhaseRad);
                    if (grid.SeekerTrackVelocityCorrelatedBiasSigmaMps > 0.0)
                    {
                        if (!seekerCorrelatedVelocityDrawn)
                        {
                            seekerCorrelatedVelocityBiasMps = TerminalLethality.DrawSeekerTrackVelocityCorrelatedBias(
                                grid.SeekerTrackVelocityCorrelatedBiasSigmaMps, ref rng);
                            seekerCorrelatedVelocityDrawn = true;
                        }

                        TerminalLethality.ApplySeekerTrackVelocityBias(ref trackVel, seekerCorrelatedVelocityBiasMps);
                    }

                    if (grid.SeekerTrackVelocityColoredNoiseSigmaMps > 0.0)
                    {
                        seekerVelocityColoredNoiseMps = seekerVelocityColoredFirst
                            ? TerminalLethality.DrawSeekerTrackVelocityCorrelatedBias(
                                grid.SeekerTrackVelocityColoredNoiseSigmaMps, ref rng)
                            : TerminalLethality.AdvanceSeekerTrackVelocityColoredNoise(
                                seekerVelocityColoredNoiseMps,
                                grid.SeekerTrackVelocityColoredNoiseSigmaMps,
                                grid.SeekerTrackVelocityColoredNoiseTauS,
                                dt,
                                ref rng);
                        seekerVelocityColoredFirst = false;
                        TerminalLethality.ApplySeekerTrackVelocityBias(ref trackVel, seekerVelocityColoredNoiseMps);
                    }

                    TerminalLethality.ApplySeekerTrackVelocityNoise(ref trackVel, grid.SeekerTrackVelocityNoiseMps, ref rng);
                }
                else
                {
                    seekerColoredFirst = true;
                    seekerColoredNoiseM = default;
                    seekerVelocityColoredFirst = true;
                    seekerVelocityColoredNoiseMps = default;
                    TerminalLethality.ApplyDatalinkTrackVelocityScaleError(
                        ref trackVel,
                        grid.DatalinkTrackVelocityScaleError,
                        grid.DatalinkTrackVelocityScaleErrorRatePerS,
                        flightTimeBefore,
                        grid.DatalinkTrackVelocityScaleErrorQuadraticPerS2,
                        grid.DatalinkTrackVelocityScaleErrorCubicPerS3,
                        grid.DatalinkTrackVelocityScaleErrorQuarticPerS4,
                        grid.DatalinkTrackVelocityScaleErrorOscillationAmplitude,
                        grid.DatalinkTrackVelocityScaleErrorOscillationRadPerS);
                    TerminalLethality.ApplyDatalinkTrackBias(ref trackPos, grid.DatalinkTrackBiasM);
                    TerminalLethality.ApplyDatalinkTrackBiasDrift(ref trackPos, grid.DatalinkTrackBiasRateMps, flightTimeBefore);
                    TerminalLethality.ApplyDatalinkTrackBias(ref trackPos, datalinkCorrelatedBiasM);
                    TerminalLethality.ApplyDatalinkTrackBias(ref trackPos, datalinkColoredNoiseM);
                    TerminalLethality.ApplyDatalinkTrackNoise(ref trackPos, grid.DatalinkTrackNoiseM, ref rng);
                    TerminalLethality.ApplyDatalinkTrackVelocityBiasWithDecay(
                        ref trackVel, grid.DatalinkTrackVelocityBiasMps, grid.DatalinkTrackVelocityBiasDecayPerS, flightTimeBefore,
                        grid.DatalinkTrackVelocityBiasOscillationRadPerS, grid.DatalinkTrackVelocityBiasOscillationPhaseRad);
                    TerminalLethality.ApplyDatalinkTrackVelocityBias(ref trackVel, datalinkCorrelatedVelocityBiasMps);
                    TerminalLethality.ApplyDatalinkTrackVelocityBias(ref trackVel, datalinkVelocityColoredNoiseMps);
                    TerminalLethality.ApplyDatalinkTrackVelocityNoise(ref trackVel, grid.DatalinkTrackVelocityNoiseMps, ref rng);
                }
                world.SetOrdnanceTrack(new OrdnanceTrackEstimate(true, trackPos, trackVel, trackAccel));
                SimWorld.AdvanceSteps(ref world, default, 1, dt);
                OrdnanceState wAfter = world.OrdnanceState;

                var tEnd = new Vec3d(
                    tStart.X + 0.5 * (vel.X + nextVel.X) * dt,
                    tStart.Y + 0.5 * (vel.Y + nextVel.Y) * dt,
                    tStart.Z);
                targetPos = tEnd;
                headingRad = nextHeading;
                speed = nextSpeed;

                var los = new Vec3d(tStart.X - wBefore.PositionM.X, tStart.Y - wBefore.PositionM.Y, tStart.Z - wBefore.PositionM.Z);
                double range = Math.Sqrt(los.X * los.X + los.Y * los.Y + los.Z * los.Z);
                var relVel = new Vec3d(vel.X - wBefore.VelocityMps.X, vel.Y - wBefore.VelocityMps.Y, vel.Z - wBefore.VelocityMps.Z);
                double closingSpeed = range > 1e-6
                    ? Math.Max(-(los.X * relVel.X + los.Y * relVel.Y + los.Z * relVel.Z) / range, 0.0)
                    : 0.0;

                Vec3d fwd = FrameRotation.Rotate(wAfter.BodyToWorld, new Vec3d(1, 0, 0));
                LethalityOutcome outcome = TerminalLethality.Evaluate(
                    in warhead, wBefore.PositionM, wAfter.PositionM, fwd, tStart, tEnd,
                    wBefore.FlightTimeS, dt, closingSpeed, ref rng);
                if (outcome.Detonated)
                {
                    // Any detonation terminates the shot; only a lethal one counts when required.
                    return CountsAsHit(in outcome);
                }
            }

            return false;
        }

        double FindFirstAndLastHit(
            double lowBound,
            double highBound,
            bool evading,
            out double firstHit,
            out double lastHit,
            out double nextUpperMiss)
        {
            firstHit = double.NaN;
            lastHit = double.NaN;
            nextUpperMiss = highBound;

            int linearSamples = Math.Clamp(
                (int)Math.Ceiling((highBound - lowBound) / TargetLinearProbeStepM),
                MinBracketSamples,
                MaxLinearBracketSamples);

            // Merge log-dense short-range probes with linear probes in sorted order.
            double logLow = Math.Max(lowBound, 100.0);
            bool useLog = highBound > logLow * 1.05;
            double logRatio = useLog ? Math.Pow(highBound / logLow, 1.0 / LogBracketSamples) : 1.0;

            int linIdx = 0;
            int logIdx = useLog ? 0 : LogBracketSamples + 1;
            double prevR = -1.0;
            bool recordNextMiss = false;

            while (linIdx <= linearSamples || logIdx <= LogBracketSamples)
            {
                double rLin = linIdx <= linearSamples
                    ? lowBound + (highBound - lowBound) * (linIdx / (double)linearSamples)
                    : double.PositiveInfinity;
                double rLog = logIdx <= LogBracketSamples
                    ? Math.Min(highBound, logLow * Math.Pow(logRatio, logIdx))
                    : double.PositiveInfinity;

                double r;
                if (rLin <= rLog)
                {
                    r = rLin;
                    linIdx++;
                }
                else
                {
                    r = rLog;
                    logIdx++;
                }

                if (r - prevR < 1e-6)
                {
                    continue;
                }

                prevR = r;
                if (TryHit(r, evading))
                {
                    if (double.IsNaN(firstHit))
                    {
                        firstHit = r;
                    }

                    lastHit = r;
                    nextUpperMiss = highBound;
                    recordNextMiss = true;
                }
                else if (recordNextMiss)
                {
                    nextUpperMiss = r;
                    recordNextMiss = false;
                }
            }

            return lastHit;
        }

        // 1. R_max: probe [MinRangeM, MaxRangeM] then binary-search upward from the furthest hitting probe.
        double rMax = 0.0;
        double firstNonEvadingHit = double.NaN;
        double lastNonEvadingHit = FindFirstAndLastHit(
            grid.MinRangeM, grid.MaxRangeM, evading: false, out firstNonEvadingHit, out _, out double upperNonEvadingMiss);
        if (!double.IsNaN(lastNonEvadingHit))
        {
            double lo = lastNonEvadingHit;
            double hi = Math.Min(grid.MaxRangeM, upperNonEvadingMiss);
            if (lo >= grid.MaxRangeM || TryHit(hi, evading: false))
            {
                rMax = hi;
            }
            else
            {
                for (int s = 0; s < grid.SearchSteps; s++)
                {
                    double mid = 0.5 * (lo + hi);
                    if (TryHit(mid, evading: false))
                    {
                        lo = mid;
                    }
                    else
                    {
                        hi = mid;
                    }
                }

                rMax = lo;
            }
        }

        // 2. R_ne: probe [MinRangeM, rMax] with evading target, then binary-search upward.
        double rNe = 0.0;
        if (rMax >= grid.MinRangeM)
        {
            double lastEvadingHit = FindFirstAndLastHit(
                grid.MinRangeM, rMax, evading: true, out _, out _, out double upperEvadingMiss);
            if (!double.IsNaN(lastEvadingHit))
            {
                double lo = lastEvadingHit;
                double hi = Math.Min(rMax, upperEvadingMiss);
                if (lo >= rMax || TryHit(hi, evading: true))
                {
                    rNe = hi;
                }
                else
                {
                    for (int s = 0; s < grid.SearchSteps; s++)
                    {
                        double mid = 0.5 * (lo + hi);
                        if (TryHit(mid, evading: true))
                        {
                            lo = mid;
                        }
                        else
                        {
                            hi = mid;
                        }
                    }

                    rNe = lo;
                }
            }
        }

        // 3. R_min: binary-search [MinRangeM, firstNonEvadingHit] for closest arming/intercept range.
        double rMin = 0.0;
        if (!double.IsNaN(firstNonEvadingHit))
        {
            if (firstNonEvadingHit <= grid.MinRangeM + 1e-6)
            {
                rMin = grid.MinRangeM;
            }
            else
            {
                double lo = grid.MinRangeM;
                double hi = firstNonEvadingHit;
                for (int s = 0; s < grid.SearchSteps; s++)
                {
                    double mid = 0.5 * (lo + hi);
                    if (TryHit(mid, evading: false))
                    {
                        hi = mid;
                    }
                    else
                    {
                        lo = mid;
                    }
                }

                rMin = Math.Min(hi, rMax);
            }
        }

        rNe = Math.Clamp(rNe, rMin, rMax);
        return new DlzRangeBracket(rMin, rNe, rMax);
    }

    private static byte[] EncodeDlzPack(DlzTable table)
    {
        using var pack = new MemoryStream();
        using var writer = new BinaryWriter(pack, Encoding.UTF8, leaveOpen: true);

        writer.Write(SimDef.Magic);
        writer.Write((ushort)1);
        writer.Write((ushort)0);
        writer.Write((ushort)SimDefRole.Dlz);
        writer.Write((ushort)1);
        writer.Write(0u);
        writer.Write((ushort)1);
        writer.Write((ushort)1);
        writer.Write((ushort)1);
        writer.Write((ushort)0);
        writer.Write(0u);

        writer.Write((uint)table.LaunchAltitudesM.Length);
        writer.Write((uint)table.LaunchMachs.Length);
        writer.Write((uint)table.TargetAltitudesM.Length);
        writer.Write((uint)table.TargetMachs.Length);
        writer.Write((uint)table.TargetAspectsRad.Length);

        WriteAxis(writer, table.LaunchAltitudesM);
        WriteAxis(writer, table.LaunchMachs);
        WriteAxis(writer, table.TargetAltitudesM);
        WriteAxis(writer, table.TargetMachs);
        WriteAxis(writer, table.TargetAspectsRad);

        foreach (DlzRangeBracket cell in table.Cells)
        {
            writer.Write(cell.RMinM);
            writer.Write(cell.RNeM);
            writer.Write(cell.RMaxM);
        }

        uint totalLength = checked((uint)pack.Length);
        pack.Position = 16;
        writer.Write(totalLength - SimDef.HeaderSize);
        pack.Position = SimDef.HeaderSize + 8;
        writer.Write(totalLength - SimDef.HeaderSize - SimDef.SectionHeaderSize);
        return pack.ToArray();
    }

    private static void WriteAxis(BinaryWriter writer, ReadOnlySpan<double> axis)
    {
        for (int i = 0; i < axis.Length; i++)
        {
            writer.Write(axis[i]);
        }
    }

    private static double[] ReadNumbers(YamlMappingNode map, string key)
    {
        if (!map.Children.TryGetValue(new YamlScalarNode(key), out YamlNode? node) || node is not YamlSequenceNode seq)
        {
            throw new InvalidDataException($"Missing sequence '{key}' in DLZ grid YAML.");
        }

        var values = new double[seq.Children.Count];
        for (int i = 0; i < seq.Children.Count; i++)
        {
            if (seq.Children[i] is not YamlScalarNode { Value: string text } ||
                !double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double v))
            {
                throw new InvalidDataException($"Invalid number in '{key}'.");
            }

            values[i] = v;
        }

        return values;
    }

    private static double ReadNumber(YamlMappingNode map, string key)
    {
        if (!map.Children.TryGetValue(new YamlScalarNode(key), out YamlNode? node) ||
            node is not YamlScalarNode { Value: string text } ||
            !double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double v))
        {
            throw new InvalidDataException($"Missing or invalid number '{key}' in DLZ grid YAML.");
        }

        return v;
    }

    private static double? ReadOptionalNumber(YamlMappingNode map, string key)
    {
        if (!map.Children.TryGetValue(new YamlScalarNode(key), out YamlNode? node))
        {
            return null;
        }

        if (node is not YamlScalarNode { Value: string text } ||
            !double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double v))
        {
            throw new InvalidDataException($"Invalid number '{key}' in DLZ grid YAML.");
        }

        return v;
    }

    private static bool? ReadOptionalBool(YamlMappingNode map, string key)
    {
        if (!map.Children.TryGetValue(new YamlScalarNode(key), out YamlNode? node))
        {
            return null;
        }

        if (node is not YamlScalarNode { Value: string text } || !bool.TryParse(text, out bool v))
        {
            throw new InvalidDataException($"Invalid boolean '{key}' in DLZ grid YAML.");
        }

        return v;
    }

    private static Vec3d? ReadOptionalVector3(YamlMappingNode map, string key)
    {
        if (!map.Children.TryGetValue(new YamlScalarNode(key), out YamlNode? node))
        {
            return null;
        }

        if (node is not YamlSequenceNode seq || seq.Children.Count != 3)
        {
            throw new InvalidDataException($"'{key}' must be a three-component number sequence [x, y, z] in DLZ grid YAML.");
        }

        Span<double> values = stackalloc double[3];
        for (int i = 0; i < 3; i++)
        {
            if (seq.Children[i] is not YamlScalarNode { Value: string text } ||
                !double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out values[i]))
            {
                throw new InvalidDataException($"Invalid number in '{key}'.");
            }
        }

        return new Vec3d(values[0], values[1], values[2]);
    }

    private static int ReadExactInt(YamlMappingNode map, string key)
    {
        if (!map.Children.TryGetValue(new YamlScalarNode(key), out YamlNode? node) ||
            node is not YamlScalarNode { Value: string text } ||
            !int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v))
        {
            throw new InvalidDataException($"Missing or invalid integer '{key}' in DLZ grid YAML.");
        }

        return v;
    }

    private static void RejectUnknownKeys(YamlMappingNode map, string[] allowedKeys, string context)
    {
        foreach (YamlNode keyNode in map.Children.Keys)
        {
            if (keyNode is not YamlScalarNode { Value: string keyName })
            {
                throw new InvalidDataException($"Non-scalar key in {context}.");
            }

            if (Array.IndexOf(allowedKeys, keyName) < 0)
            {
                throw new InvalidDataException($"Unknown key '{keyName}' in {context}.");
            }
        }
    }

    private static void ValidateYamlStructure(string source)
    {
        var parser = new Parser(new StringReader(source));
        int depth = 0;
        while (parser.MoveNext())
        {
            switch (parser.Current)
            {
                case AnchorAlias:
                case NodeEvent node when !node.Anchor.IsEmpty || !node.Tag.IsEmpty:
                    throw new InvalidDataException("YAML aliases, anchors and explicit tags are unsupported.");
                case MappingStart or SequenceStart:
                    if (++depth > 16)
                    {
                        throw new InvalidDataException("YAML nesting exceeds the supported depth.");
                    }

                    break;
                case MappingEnd or SequenceEnd:
                    depth--;
                    break;
            }
        }
    }
}
