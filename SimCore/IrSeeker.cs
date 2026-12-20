using System;
using System.Diagnostics.CodeAnalysis;
using SimCore.Contracts;

namespace SimCore;

/// <summary>Passive infrared seeker generation modelled by <see cref="IrSeekerKernel"/>.</summary>
public enum IrSeekerKind : byte
{
    /// <summary>Uncooled PbS SWIR spin-scan AM reticle (AIM-9B / R-3S class). Tail-aspect only; no IRCCM.</summary>
    Gen1Reticle = 1,

    /// <summary>Cooled 77 K InSb MWIR con-scan FM / rosette seeker (AIM-9L/M, R-60M class). All-aspect; kinematic IRCCM.</summary>
    Gen2Rosette = 2,

    /// <summary>Cooled dual-band seeker (MWIR/SWIR two-colour ratio, or MWIR/Near-UV silhouette with night rosette fallback).</summary>
    Gen3TwoColor = 3,

    /// <summary>Gen 4 staring 64x64 imaging infrared focal-plane array with composable IIR processing.</summary>
    Gen4Iir = 4,
}

/// <summary>Tracking phase of the IR seeker state machine.</summary>
public enum IrSeekerPhase : byte
{
    /// <summary>No tone yet; no autonomous scan is performed (the gimbal holds its caged/slaved boresight).</summary>
    Searching = 0,

    /// <summary>Tone established; the gimbal is slewing toward the tracked centroid and an angle-rate estimate is emitted.</summary>
    Locked = 1,

    /// <summary>Gen 2 / Gen 3 rosette-fallback kinematic IRCCM coast: gimbal rate memory is held and the dwell gate is narrowed.</summary>
    Coasting = 2,

    /// <summary>A previously established lock was broken (sun, dazzle, gimbal stop, slew saturation, SNR loss or coast expiry). Reacquisition is allowed.</summary>
    Lost = 3,
}

/// <summary>Signal-processing mode actually in use by the seeker on the latest tick.</summary>
public enum IrSeekerMode : byte
{
    /// <summary>Not yet resolved (default pre-first-tick state only).</summary>
    None = 0,

    /// <summary>Gen 1 polar AM reticle summation with central dead-zone window and lamp DIRCM pull.</summary>
    ReticleAm = 1,

    /// <summary>Gen 2 all-aspect con-scan FM / rosette MWIR tracking with dual-trigger kinematic IRCCM.</summary>
    RosetteFm = 2,

    /// <summary>Gen 3 MWIR/SWIR two-colour ratio gating (<c>R_m = E_MWIR / max(E_SWIR, eps)</c>).</summary>
    TwoColorRatio = 3,

    /// <summary>Gen 3 daytime MWIR/Near-UV negative-contrast silhouette tracking.</summary>
    TwoColorNearUv = 4,

    /// <summary>Gen 3 night fallback: MWIR tracking with the Gen 2 rosette kinematic IRCCM (no spectral gate).</summary>
    RosetteFallback = 5,

    /// <summary>Gen 4 64x64 imaging FPA: background suppression, CCL, NCC/kinematic tracking and inertial coast.</summary>
    ImagingFpa = 6,
}

/// <summary>
/// Composable Gen 4 imaging-infrared processing capabilities. Disabled flags genuinely skip
/// their processing stages; the named era presets select historically plausible combinations.
/// </summary>
[Flags]
[SuppressMessage("Naming", "CA1711:Identifiers should not have incorrect suffix", Justification = "Task contract requires the composable IirCapabilityFlags name.")]
public enum IirCapabilityFlags : ushort
{
    None = 0,

    /// <summary>Separable 9x9 local box-mean high-pass residual before MAD thresholding.</summary>
    LocalBackgroundFilter = 1 << 0,

    /// <summary>Frame-level AGC integration-time compression when peak flux exceeds E_sat.</summary>
    AgcIntegrationControl = 1 << 1,

    /// <summary>Resolved-regime 9x9 silhouette NCC with clean-frame EMA template adaptation.</summary>
    SilhouetteNcc = 1 << 2,

    /// <summary>Fixed 8-slot point-regime blob persistence and flare split/merge rejection.</summary>
    MultiBlobPersistence = 1 << 3,

    /// <summary>Late-terminal optical expansion t_go = theta / theta_dot and measured closure provenance.</summary>
    OpticalExpansionTgo = 1 << 4,

    /// <summary>Live DigitalHybridGnc + active ImuIns inertial coast and active gimbal slaving.</summary>
    InsTerminalCoast = 1 << 5,

    /// <summary>Optional MWIR/SWIR spectral pre-gate on candidate blobs.</summary>
    DualBandSpectralGate = 1 << 6,

    /// <summary>All defined IIR capability bits.</summary>
    DefinedMask = LocalBackgroundFilter | AgcIntegrationControl | SilhouetteNcc |
        MultiBlobPersistence | OpticalExpansionTgo | InsTerminalCoast | DualBandSpectralGate,
}

/// <summary>Named historical Gen 4 IIR capability presets.</summary>
public static class IirCapabilityPresets
{
    /// <summary>Early imaging contrast seeker (AGM-65D class): local background filter + AGC only.</summary>
    public const IirCapabilityFlags EarlyContrastAgm65D =
        IirCapabilityFlags.LocalBackgroundFilter | IirCapabilityFlags.AgcIntegrationControl;

    /// <summary>Modern within-visual-range IIR (AIM-9X / ASRAAM class), the Gen 4 default.</summary>
    public const IirCapabilityFlags ModernWvrIir =
        IirCapabilityFlags.LocalBackgroundFilter | IirCapabilityFlags.AgcIntegrationControl |
        IirCapabilityFlags.SilhouetteNcc | IirCapabilityFlags.OpticalExpansionTgo |
        IirCapabilityFlags.InsTerminalCoast;

    /// <summary>Advanced multi-blob / dual-band IIR (Python-5 / IRIS-T class): all capability bits.</summary>
    public const IirCapabilityFlags AdvancedMultiBlobDualBand = IirCapabilityFlags.DefinedMask;
}

/// <summary>
/// Immutable, validated Gen 1-3 infrared seeker description. Defaults are chosen per generation by
/// <see cref="Default(IrSeekerKind, IrSeekerMode)"/>; a bare <c>new IrSeekerSpec()</c> carries the Gen 1
/// reticle defaults. All values are linear SI doubles (radians, seconds, hertz, W/m^2).
/// </summary>
public sealed record IrSeekerSpec
{
    // ------------------------------------------------------------------ kind / mode

    /// <summary>Seeker generation. Property defaults describe <see cref="IrSeekerKind.Gen1Reticle"/>; use <see cref="Default"/> for Gen 2/3.</summary>
    public IrSeekerKind Kind { get; init; } = IrSeekerKind.Gen1Reticle;

    /// <summary>
    /// Optional variant selection. <see cref="IrSeekerMode.None"/> selects the generation default
    /// (Gen 1 reticle AM, Gen 2 rosette FM, Gen 3 MWIR/SWIR two-colour ratio). For Gen 3,
    /// <see cref="IrSeekerMode.TwoColorNearUv"/> selects the Stinger-POST-style MWIR/Near-UV
    /// variant that falls back to MWIR + rosette kinematic gating at night.
    /// </summary>
    public IrSeekerMode PreferredMode { get; init; } = IrSeekerMode.None;

    // ------------------------------------------------------------------ detector / cryogenics

    /// <summary>
    /// Read-noise equivalent irradiance of the cooled (or inherently uncooled Gen 1) detector, W/m^2.
    /// Defaults: Gen 1 5e-8 (uncooled PbS), Gen 2 5e-8 (cooled InSb read-noise floor; with the 0.007 rad
    /// instantaneous FOV the BLIP term dominates the total in-band noise at clear-sky night), Gen 3 1e-10.
    /// </summary>
    public double NoiseEquivalentIrradianceWm2 { get; init; } = 5.0e-8;

    /// <summary>Degraded NEI after cryo-coolant exhaustion, W/m^2. Defaults: Gen 1 5e-8 (unused), Gen 2/3 2e-5.</summary>
    public double UncooledNoiseEquivalentIrradianceWm2 { get; init; } = 5.0e-8;

    /// <summary>Cryo-coolant endurance, s. Decremented every powered/uncaged tick for Gen 2/3; 0 for uncooled Gen 1. Defaults: Gen 1 0, Gen 2/3 60.</summary>
    public double CoolantDurationS { get; init; }

    /// <summary>
    /// Band BLIP shot-noise coefficient c_b in <c>N_eff^2 = NEI_eff^2 + c_b * E_bgPixel_b</c>, W/m^2.
    /// <c>E_bgPixel_b</c> is the target-plane sky/terrain plus foreground path radiance irradiance
    /// reported by <see cref="OpticalPathIntegrator"/> for the seeker IFOV. This is the
    /// foreground-L_path BLIP term that sets the sky-background-limited acquisition range.
    /// Defaults calibrated against the Phase 4A physical signatures (see kernel remarks).
    /// </summary>
    public double SwirBlipNoiseCoefficientWm2 { get; init; } = 8.0e-7;

    /// <summary>
    /// MWIR (MWIR_Cont + MWIR_Plume) band BLIP shot-noise coefficient, W/m^2. Defaults: Gen 1/Gen 3
    /// 8e-11, Gen 2 4.2e-9. The Gen 2 value is calibrated together with the 0.007 rad instantaneous
    /// FOV and 5e-8 read-noise floor so the night acquisition range is sky-background limited:
    /// MIL front ~6.5 km, MIL tail ~7.75 km, afterburner tail 22.0 km (fails at 22.25 km).
    /// </summary>
    public double MwirBlipNoiseCoefficientWm2 { get; init; } = 8.0e-11;

    /// <summary>Near-UV band BLIP shot-noise coefficient, W/m^2. Default 2e-13.</summary>
    public double NearUvBlipNoiseCoefficientWm2 { get; init; } = 2.0e-13;

    /// <summary>Near-UV channel read-noise equivalent irradiance, W/m^2 (Gen 3 Near-UV mode). Default 5e-8.</summary>
    public double NearUvNoiseEquivalentIrradianceWm2 { get; init; } = 5.0e-8;

    // ------------------------------------------------------------------ optics / gimbal

    /// <summary>
    /// Half-angle radius of the seeker scan/tracking field of view (the acquisition gate, reticle
    /// normalisation and gimbal tracking-loss bound), rad. Legacy name retained because it is the
    /// persisted/YAML field; <see cref="ScanFovRad"/> is the preferred descriptive alias.
    /// Defaults: Gen 1 0.05 (2.86 deg), Gen 2/3 0.035 (2.0 deg).
    /// </summary>
    public double FieldOfViewRad { get; init; } = 0.05;

    /// <summary>
    /// Init alias of <see cref="FieldOfViewRad"/>: the half-angle scan/tracking field of view
    /// (acquisition gate, reticle radius normalisation, gimbal/centroid tracking-loss bound,
    /// narrow-gate clamp and lamp-pull FOV test), rad. It is the same value as the legacy
    /// <see cref="FieldOfViewRad"/> property.
    /// </summary>
    public double ScanFovRad
    {
        get => FieldOfViewRad;
        init => FieldOfViewRad = value;
    }

    /// <summary>
    /// Half-angle radius of the seeker instantaneous field of view (the single detector pixel /
    /// dwell solid angle used for optical-path background and BLIP irradiance), rad. This is
    /// separate from the scan/tracking gate <see cref="ScanFovRad"/>; it must be positive and not
    /// exceed the scan FOV. Defaults: bare spec and Gen 1 0.05, Gen 2 0.007, Gen 3 0.035.
    /// </summary>
    public double IfovRad { get; init; } = 0.05;

    /// <summary>Mechanical gimbal deflection limit measured from body FRD +X, rad. Defaults: Gen 1 0.45 (25.8 deg), Gen 2 0.9 (51.6 deg), Gen 3 1.0472 (60 deg).</summary>
    public double GimbalLimitRad { get; init; } = 0.45;

    /// <summary>Maximum gimbal slew rate, rad/s. Defaults: Gen 1 1.0472 (60 deg/s), Gen 2 1.0472 (60 deg/s), Gen 3 1.3090 (75 deg/s).</summary>
    public double MaxSlewRateRadps { get; init; } = 1.0471975511965976;

    /// <summary>
    /// Gimbal precession gain K_g in rad/s of commanded gimbal rate per unit of normalised centroid
    /// error (Gen 1: <c>omega_cmd = clamp(K_g * e_AM, |omega| &lt;= MaxSlewRateRadps)</c>; Gen 2/3: same
    /// form using the energy-weighted centroid error). Defaults: Gen 1 1.5, Gen 2 1.4, Gen 3 1.6.
    /// </summary>
    public double ReticleGainRadpsPerUnit { get; init; } = 1.5;

    // ------------------------------------------------------------------ thresholds

    /// <summary>Minimum SNR for acquisition (Searching/Lost -> Locked). Defaults: Gen 1/Gen 3 2.0, Gen 2 5.5.</summary>
    public double AcquisitionSnrThreshold { get; init; } = 2.0;

    /// <summary>
    /// Minimum SNR for holding a lock; below this the lock is lost. Defaults: Gen 1/Gen 3 1.4,
    /// Gen 2 2.75 (must not exceed acquisition threshold). Also exposed as the init alias
    /// <see cref="TrackDropSnrThreshold"/>.
    /// </summary>
    public double TrackSnrThreshold { get; init; } = 1.4;

    /// <summary>
    /// Init alias of <see cref="TrackSnrThreshold"/>: the minimum SNR for holding a track (the
    /// track-drop threshold). It is the same value as the canonical <see cref="TrackSnrThreshold"/>.
    /// </summary>
    public double TrackDropSnrThreshold
    {
        get => TrackSnrThreshold;
        init => TrackSnrThreshold = value;
    }

    /// <summary>Magnitude cap applied to the emitted LOS rate, rad/s. Default 5.0.</summary>
    public double MaxLosRateRadps { get; init; } = 5.0;

    // ------------------------------------------------------------------ reticle / scan

    /// <summary>
    /// Spin / scan frequency in hertz. Gen 1: AM reticle spin omega_r = 2*pi*ReticleSpinHz (default
    /// 100 Hz, 70-125 Hz band). Gen 2/3 rosette/con-scan: 275 Hz. Also the reticle frequency a
    /// modulated arc-lamp DIRCM must match to inject the rotating false vector.
    /// </summary>
    public double ReticleSpinHz { get; init; } = 100.0;

    /// <summary>Normalised reticle radius of the central dead zone (Gen 1 only; Gen 2/3 use no dead zone). Defaults: Gen 1 0.15, Gen 2/3 0.0.</summary>
    public double DeadZoneRadius { get; init; } = 0.15;

    /// <summary>Normalised reticle radius where the dead-zone window reaches unity (Gen 1 only). Defaults: Gen 1 0.45, Gen 2/3 1.0.</summary>
    public double LinearZoneRadius { get; init; } = 0.45;

    // ------------------------------------------------------------------ IRCCM (Gen 2 / Gen 3 rosette fallback)

    /// <summary>
    /// Brightness-jump trigger eta: coast when the current in-gate energy exceeds eta times the tracked
    /// reference baseline, <c>E_gate(t) &gt; eta * E_track(t^-)</c>. The baseline is an EMA of prior
    /// tracked in-gate energy (see <see cref="IrccmBrightnessBaselineTauS"/>). Defaults: Gen 1 and Gen 3
    /// 1.5 (150% of baseline); Gen 2 1.2. The Gen 2 value is calibrated against the hardened thermal
    /// signatures and the continuum-dominated MTV flare: the brightest flare ignition raises the
    /// in-gate energy by only ~1.4-1.5x over a near-head-on MIL target, so eta = 1.5 coasts too late
    /// (after the flare has already pulled the tracked centroid/rate memory), whereas eta = 1.2 trips
    /// on the earliest 20% rise while the rate memory is still the clean pre-ignition aircraft LOS rate.
    /// </summary>
    public double IrccmBrightnessJumpEta { get; init; } = 1.5;
    /// <summary>
    /// Time constant of the tracked-energy reference baseline EMA used by the brightness-jump trigger, s.
    /// Defaults: Gen 1 and Gen 3 0.5 s; Gen 2 0.10 s. A fast baseline is needed because a closing
    /// afterburner target raises the received 1/R^2 energy on a second-scale ramp, while an MTV flare
    /// ignition has a 0.08 s rise. The baseline alone is not sufficient at high closure acceleration
    /// (the steady EMA lag ratio is ~1 + tau * dlnE/dt), so the brightness-jump trigger also requires
    /// the abruptness guard <see cref="IrccmBrightnessMinStepRatio"/>: the raw one-tick step excess
    /// must be a large enough fraction of the EMA-lag excess.
    /// </summary>
    public double IrccmBrightnessBaselineTauS { get; init; } = 0.5;

    /// <summary>
    /// Abruptness guard for the brightness-jump trigger: in addition to
    /// <c>E_gate(t) &gt; eta * E_track(t^-)</c>, the raw one-tick step excess must be a large enough
    /// fraction of the EMA-lag excess, <c>(E_gate/E_raw(t^-) - 1) &gt; ratio * (E_gate/E_track(t^-) - 1)</c>,
    /// where <c>E_raw(t^-)</c> is the unsmoothed tracked energy of the previous tick
    /// (state field <see cref="IrSeekerState.TrackInstantIrradianceWm2"/>). A smooth closure ramp is a
    /// steady exponential growth: the EMA ratio rises far above eta while each raw one-tick step is only
    /// a few percent, so the excess ratio stays near dt/tau (~0.09 for Gen 2). A flare ignition raises the
    /// energy abruptly, so its raw step excess is 40% or more of the EMA-lag excess at the trigger tick.
    /// Default 0.15 for every generation; only Gen 2 and the Gen 3 rosette fallback evaluate IRCCM.
    /// A value of 0 disables the guard; values above 1 are invalid.
    /// </summary>
    public double IrccmBrightnessMinStepRatio { get; init; } = 0.15;

    /// <summary>Centroid-jump trigger theta_step, rad: coast when the measured in-gate centroid error moves by more than this in one tick. Default 0.5 deg (0.0087266 rad).</summary>
    public double IrccmCentroidStepRad { get; init; } = 0.008726646259971648;

    /// <summary>Lower bound of the gimbal rate-memory coast duration, s. Default 0.4.</summary>
    public double IrccmCoastMinS { get; init; } = 0.4;

    /// <summary>Upper bound of the gimbal rate-memory coast duration, s. Default 1.2.</summary>
    public double IrccmCoastMaxS { get; init; } = 1.2;

    /// <summary>Nominal coast duration, s; the effective duration is clamped to [IrccmCoastMinS, IrccmCoastMaxS]. Default 0.8.</summary>
    public double IrccmCoastDurationS { get; init; } = 0.8;

    /// <summary>Narrowed rosette dwell-gate radius used while coasting, rad. Default 0.75 deg (0.01308997 rad), clamped to the IFOV; a flare that has drifted more than this from the extrapolated boresight is excluded at coast expiry.</summary>
    public double IrccmNarrowGateRad { get; init; } = 0.01308996938995747;

    /// <summary>Exponential decay rate of the held LOS rate output during coast, 1/s. Default 0.25 (the gimbal itself keeps the memorised rate).</summary>
    public double IrccmCoastRateDecayPerS { get; init; } = 0.25;

    /// <summary>Tolerance |f_beam - ReticleSpinHz| for a modulated arc-lamp to couple into the reticle, Hz. Default 2.0.</summary>
    public double IrccmLampFrequencyToleranceHz { get; init; } = 2.0;

    // ------------------------------------------------------------------ Gen 3 spectral gates

    /// <summary>Two-colour rejection threshold: a dwell with <c>R_m = E_MWIR / max(E_SWIR, eps) &lt; threshold</c> is rejected as a hot-blackbody decoy. Default 1.5.</summary>
    public double TwoColorRatioThreshold { get; init; } = 1.5;

    /// <summary>Ratio denominator noise floor eps_noise, W/m^2. Default 1e-18 (matches OpticalPathIntegrator.TwoColorNoiseFloorWm2).</summary>
    public double TwoColorNoiseFloorWm2 { get; init; } = 1e-18;

    /// <summary>Near-UV silhouette gate: a dwell is admissible only when its signed Near-UV contrast is below minus this value, W/m^2. Default 1e-8.</summary>
    public double NearUvNegativeThresholdWm2 { get; init; } = 1.0e-8;

    /// <summary>Boresight near-UV background pixel irradiance above which the Near-UV variant is in daytime silhouette mode rather than night rosette fallback, W/m^2. Default 1e-5.</summary>
    public double NearUvDaylightThresholdWm2 { get; init; } = 1.0e-5;

    // ------------------------------------------------------------------ sun exclusion / DIRCM dazzle

    /// <summary>Half-angle of the solar exclusion / dazzle cone around the seeker boresight, rad. Default 15 deg (0.261799 rad).</summary>
    public double SunExclusionHalfAngleRad { get; init; } = 0.2617993877991494;

    /// <summary>In-band solar irradiance above which the sun direction inside the exclusion cone breaks or refuses lock, W/m^2. Default 1e-3.</summary>
    public double SunDazzleThresholdWm2 { get; init; } = 1.0e-3;

    /// <summary>In-band laser DIRCM on-dome irradiance at which the detector is treated as saturated/dazzled and lock breaks, W/m^2. Default 1e-3.</summary>
    public double LaserDazzleThresholdWm2 { get; init; } = 1.0e-3;

    // ------------------------------------------------------------------ Gen 4 composable IIR

    /// <summary>
    /// Composable Gen 4 IIR processing flags. Neutral (<see cref="IirCapabilityFlags.None"/>) on
    /// legacy Gen 1-3 defaults so existing packs remain byte-identical; <see cref="Default"/> selects
    /// the Modern WVR preset for <see cref="IrSeekerKind.Gen4Iir"/>.
    /// </summary>
    public IirCapabilityFlags IirCapabilityFlags { get; init; } = IirCapabilityFlags.None;

    /// <summary>Init alias of <see cref="IirCapabilityFlags"/> for callers that prefer a shorter noun.</summary>
    public IirCapabilityFlags IirCapabilities
    {
        get => IirCapabilityFlags;
        init => IirCapabilityFlags = value;
    }

    /// <summary>Gen 4 FPA frame rate in hertz; finite in [30, 60], default 30 for Gen 4.</summary>
    public double FpaUpdateHz { get; init; }

    /// <summary>Focal-plane well-capacity saturation irradiance E_sat in W/m^2; finite positive, default 1e-3 for Gen 4.</summary>
    public double SaturationIrradianceWm2 { get; init; }

    /// <summary>Resolved-regime NCC below which correlation lock is lost; finite in (0, 1], default 0.65.</summary>
    public double NccBreakThreshold { get; init; }

    /// <summary>Clean-frame EMA template adaptation weight; finite in (0, 1], default 0.20.</summary>
    public double NccAdaptAlpha { get; init; }

    /// <summary>CMOS ROIC radial veiling-glare halo scale radius in pixels; finite in (0, 64], default 8.</summary>
    public double VeilingGlareRadiusPx { get; init; }

    /// <summary>CMOS ROIC radial veiling-glare halo radial exponent; finite in (0, 4], default 0.75.</summary>
    public double VeilingGlareExponent { get; init; }

    /// <summary>AGC target peak fraction of E_sat after integration-time compression; finite in (0, 1], default 0.80.</summary>
    public double AgcHeadroomRatio { get; init; }

    /// <summary>Named early imaging contrast (AGM-65D class) capability preset.</summary>
    public static IirCapabilityFlags EarlyContrastCapabilities => IirCapabilityPresets.EarlyContrastAgm65D;

    /// <summary>Named modern WVR IIR (AIM-9X / ASRAAM class) capability preset.</summary>
    public static IirCapabilityFlags ModernWvrCapabilities => IirCapabilityPresets.ModernWvrIir;

    /// <summary>Named advanced multi-blob / dual-band (Python-5 / IRIS-T class) capability preset.</summary>
    public static IirCapabilityFlags AdvancedMultiBlobCapabilities => IirCapabilityPresets.AdvancedMultiBlobDualBand;

    /// <summary>True when any Gen 4 composable IIR field differs from its neutral legacy default.</summary>
    public bool HasNonDefaultIirFields =>
        IirCapabilityFlags != SimCore.IirCapabilityFlags.None || FpaUpdateHz != 0.0 || SaturationIrradianceWm2 != 0.0 ||
        NccBreakThreshold != 0.0 || NccAdaptAlpha != 0.0 || VeilingGlareRadiusPx != 0.0 ||
        VeilingGlareExponent != 0.0 || AgcHeadroomRatio != 0.0;

    /// <summary>
    /// Factory for the generation defaults. <paramref name="preferredMode"/> may be
    /// <see cref="IrSeekerMode.None"/> (generation default) or a mode valid for that generation;
    /// the usual non-default choice is <c>Default(IrSeekerKind.Gen3TwoColor, IrSeekerMode.TwoColorNearUv)</c>.
    /// </summary>
    public static IrSeekerSpec Default(IrSeekerKind kind, IrSeekerMode preferredMode = IrSeekerMode.None)
    {
        switch (kind)
        {
            case IrSeekerKind.Gen1Reticle:
                return new IrSeekerSpec
                {
                    Kind = IrSeekerKind.Gen1Reticle,
                    PreferredMode = preferredMode,
                    NoiseEquivalentIrradianceWm2 = 5.0e-8,
                    UncooledNoiseEquivalentIrradianceWm2 = 5.0e-8,
                    CoolantDurationS = 0.0,
                    FieldOfViewRad = 0.05,
                    IfovRad = 0.05,
                    GimbalLimitRad = 0.45,
                    MaxSlewRateRadps = 1.0471975511965976,
                    ReticleGainRadpsPerUnit = 1.5,
                    AcquisitionSnrThreshold = 2.0,
                    TrackSnrThreshold = 1.4,
                    MaxLosRateRadps = 5.0,
                    ReticleSpinHz = 100.0,
                    DeadZoneRadius = 0.15,
                    LinearZoneRadius = 0.45,
                    IrccmBrightnessJumpEta = 1.5,
                    IrccmBrightnessBaselineTauS = 0.5,
                    IrccmBrightnessMinStepRatio = 0.15,
                    IrccmCentroidStepRad = 0.008726646259971648,
                    IrccmCoastMinS = 0.4,
                    IrccmCoastMaxS = 1.2,
                    IrccmCoastDurationS = 0.8,
                    IrccmNarrowGateRad = 0.01308996938995747,
                    IrccmCoastRateDecayPerS = 0.25,
                    IrccmLampFrequencyToleranceHz = 2.0,
                    TwoColorRatioThreshold = 1.5,
                    TwoColorNoiseFloorWm2 = 1e-18,
                    NearUvNegativeThresholdWm2 = 1.0e-8,
                    NearUvNoiseEquivalentIrradianceWm2 = 5.0e-8,
                    NearUvDaylightThresholdWm2 = 1.0e-5,
                    SunExclusionHalfAngleRad = 0.2617993877991494,
                    SunDazzleThresholdWm2 = 1.0e-3,
                    LaserDazzleThresholdWm2 = 1.0e-3,
                    SwirBlipNoiseCoefficientWm2 = 8.0e-7,
                    MwirBlipNoiseCoefficientWm2 = 8.0e-11,
                    NearUvBlipNoiseCoefficientWm2 = 2.0e-13,
                };

            case IrSeekerKind.Gen2Rosette:
                return new IrSeekerSpec
                {
                    Kind = IrSeekerKind.Gen2Rosette,
                    PreferredMode = preferredMode,
                    NoiseEquivalentIrradianceWm2 = 5.0e-8,
                    UncooledNoiseEquivalentIrradianceWm2 = 2.0e-5,
                    CoolantDurationS = 60.0,
                    FieldOfViewRad = 0.035,
                    IfovRad = 0.007,
                    GimbalLimitRad = 0.9,
                    MaxSlewRateRadps = 1.0471975511965976,
                    ReticleGainRadpsPerUnit = 1.4,
                    AcquisitionSnrThreshold = 5.5,
                    TrackSnrThreshold = 2.75,
                    MaxLosRateRadps = 5.0,
                    ReticleSpinHz = 275.0,
                    DeadZoneRadius = 0.0,
                    LinearZoneRadius = 1.0,
                    IrccmBrightnessJumpEta = 1.2,
                    IrccmBrightnessBaselineTauS = 0.10,
                    IrccmBrightnessMinStepRatio = 0.15,
                    IrccmCentroidStepRad = 0.008726646259971648,
                    IrccmCoastMinS = 0.4,
                    IrccmCoastMaxS = 1.2,
                    IrccmCoastDurationS = 0.8,
                    IrccmNarrowGateRad = 0.01308996938995747,
                    IrccmCoastRateDecayPerS = 0.25,
                    IrccmLampFrequencyToleranceHz = 2.0,
                    TwoColorRatioThreshold = 1.5,
                    TwoColorNoiseFloorWm2 = 1e-18,
                    NearUvNegativeThresholdWm2 = 1.0e-8,
                    NearUvNoiseEquivalentIrradianceWm2 = 5.0e-8,
                    NearUvDaylightThresholdWm2 = 1.0e-5,
                    SunExclusionHalfAngleRad = 0.2617993877991494,
                    SunDazzleThresholdWm2 = 1.0e-3,
                    LaserDazzleThresholdWm2 = 1.0e-3,
                    SwirBlipNoiseCoefficientWm2 = 8.0e-7,
                    MwirBlipNoiseCoefficientWm2 = 4.2e-9,
                    NearUvBlipNoiseCoefficientWm2 = 2.0e-13,
                };

            case IrSeekerKind.Gen3TwoColor:
                return new IrSeekerSpec
                {
                    Kind = IrSeekerKind.Gen3TwoColor,
                    PreferredMode = preferredMode,
                    NoiseEquivalentIrradianceWm2 = 1.0e-10,
                    UncooledNoiseEquivalentIrradianceWm2 = 2.0e-5,
                    CoolantDurationS = 60.0,
                    FieldOfViewRad = 0.035,
                    IfovRad = 0.035,
                    GimbalLimitRad = 1.0471975511965976,
                    MaxSlewRateRadps = 1.3089969389957472,
                    ReticleGainRadpsPerUnit = 1.6,
                    AcquisitionSnrThreshold = 2.0,
                    TrackSnrThreshold = 1.4,
                    MaxLosRateRadps = 5.0,
                    ReticleSpinHz = 275.0,
                    DeadZoneRadius = 0.0,
                    LinearZoneRadius = 1.0,
                    IrccmBrightnessJumpEta = 1.5,
                    IrccmBrightnessBaselineTauS = 0.5,
                    IrccmBrightnessMinStepRatio = 0.15,
                    IrccmCentroidStepRad = 0.008726646259971648,
                    IrccmCoastMinS = 0.4,
                    IrccmCoastMaxS = 1.2,
                    IrccmCoastDurationS = 0.8,
                    IrccmNarrowGateRad = 0.01308996938995747,
                    IrccmCoastRateDecayPerS = 0.25,
                    IrccmLampFrequencyToleranceHz = 2.0,
                    TwoColorRatioThreshold = 1.5,
                    TwoColorNoiseFloorWm2 = 1e-18,
                    NearUvNegativeThresholdWm2 = 1.0e-8,
                    NearUvNoiseEquivalentIrradianceWm2 = 5.0e-8,
                    NearUvDaylightThresholdWm2 = 1.0e-5,
                    SunExclusionHalfAngleRad = 0.2617993877991494,
                    SunDazzleThresholdWm2 = 1.0e-3,
                    LaserDazzleThresholdWm2 = 1.0e-3,
                    SwirBlipNoiseCoefficientWm2 = 8.0e-7,
                    MwirBlipNoiseCoefficientWm2 = 8.0e-11,
                    NearUvBlipNoiseCoefficientWm2 = 2.0e-13,
                };

            case IrSeekerKind.Gen4Iir:
                return new IrSeekerSpec
                {
                    Kind = IrSeekerKind.Gen4Iir,
                    PreferredMode = preferredMode == IrSeekerMode.None ? IrSeekerMode.ImagingFpa : preferredMode,
                    NoiseEquivalentIrradianceWm2 = 2.2e-8,
                    UncooledNoiseEquivalentIrradianceWm2 = 2.0e-5,
                    CoolantDurationS = 0.0,
                    // 3.5 degree full FOV -> 0.03054326 rad half-angle; 64 pixels -> 0.95448 mrad/px.
                    FieldOfViewRad = 0.0305432619099008,
                    IfovRad = 0.0009544769346844,
                    GimbalLimitRad = 1.5,
                    MaxSlewRateRadps = 1.7453292519943295,
                    ReticleGainRadpsPerUnit = 2.0,
                    AcquisitionSnrThreshold = 6.0,
                    TrackSnrThreshold = 3.0,
                    MaxLosRateRadps = 8.0,
                    ReticleSpinHz = 275.0,
                    DeadZoneRadius = 0.0,
                    LinearZoneRadius = 1.0,
                    IrccmBrightnessJumpEta = 1.5,
                    IrccmBrightnessBaselineTauS = 0.5,
                    IrccmBrightnessMinStepRatio = 0.15,
                    IrccmCentroidStepRad = 0.008726646259971648,
                    IrccmCoastMinS = 0.4,
                    IrccmCoastMaxS = 1.2,
                    IrccmCoastDurationS = 0.8,
                    IrccmNarrowGateRad = 0.01308996938995747,
                    IrccmCoastRateDecayPerS = 0.25,
                    IrccmLampFrequencyToleranceHz = 2.0,
                    TwoColorRatioThreshold = 1.5,
                    TwoColorNoiseFloorWm2 = 1e-18,
                    NearUvNegativeThresholdWm2 = 1.0e-8,
                    NearUvNoiseEquivalentIrradianceWm2 = 5.0e-8,
                    NearUvDaylightThresholdWm2 = 1.0e-5,
                    SunExclusionHalfAngleRad = 0.2617993877991494,
                    SunDazzleThresholdWm2 = 1.0e-3,
                    LaserDazzleThresholdWm2 = 1.0e-3,
                    SwirBlipNoiseCoefficientWm2 = 1.0e-8,
                    MwirBlipNoiseCoefficientWm2 = 1.0e-9,
                    NearUvBlipNoiseCoefficientWm2 = 2.0e-13,
                    IirCapabilityFlags = IirCapabilityPresets.ModernWvrIir,
                    FpaUpdateHz = 30.0,
                    SaturationIrradianceWm2 = 1.0e-3,
                    NccBreakThreshold = 0.65,
                    NccAdaptAlpha = 0.20,
                    VeilingGlareRadiusPx = 8.0,
                    VeilingGlareExponent = 0.75,
                    AgcHeadroomRatio = 0.80,
                };

            default:
                throw new ArgumentOutOfRangeException(nameof(kind), "Undefined IR seeker kind.");
        }
    }

    /// <summary>
    /// Validates every authored value. Throws <see cref="ArgumentOutOfRangeException"/> for undefined
    /// enums, non-finite or out-of-domain numbers, and inconsistent dependent bounds.
    /// </summary>
    public void Validate()
    {
        if (Kind is not (IrSeekerKind.Gen1Reticle or IrSeekerKind.Gen2Rosette or IrSeekerKind.Gen3TwoColor or IrSeekerKind.Gen4Iir))
        {
            throw new ArgumentOutOfRangeException(nameof(Kind), "Undefined IR seeker kind.");
        }

        if (PreferredMode != IrSeekerMode.None)
        {
            bool modeValid = Kind switch
            {
                IrSeekerKind.Gen1Reticle => PreferredMode == IrSeekerMode.ReticleAm,
                IrSeekerKind.Gen2Rosette => PreferredMode == IrSeekerMode.RosetteFm,
                IrSeekerKind.Gen3TwoColor => PreferredMode is IrSeekerMode.TwoColorRatio or IrSeekerMode.TwoColorNearUv,
                IrSeekerKind.Gen4Iir => PreferredMode == IrSeekerMode.ImagingFpa,
                _ => false,
            };
            if (!modeValid)
            {
                throw new ArgumentOutOfRangeException(nameof(PreferredMode), "PreferredMode is not valid for this IR seeker kind.");
            }
        }

        if (!Positive(NoiseEquivalentIrradianceWm2))
        {
            throw new ArgumentOutOfRangeException(nameof(NoiseEquivalentIrradianceWm2), "NEI must be finite and positive.");
        }

        if (!Positive(UncooledNoiseEquivalentIrradianceWm2))
        {
            throw new ArgumentOutOfRangeException(nameof(UncooledNoiseEquivalentIrradianceWm2), "Uncooled NEI must be finite and positive.");
        }

        if (UncooledNoiseEquivalentIrradianceWm2 < NoiseEquivalentIrradianceWm2)
        {
            throw new ArgumentOutOfRangeException(nameof(UncooledNoiseEquivalentIrradianceWm2), "Uncooled NEI must not be better than the cooled/current NEI.");
        }

        if (!NonNegative(CoolantDurationS) ||
            ((Kind is IrSeekerKind.Gen2Rosette or IrSeekerKind.Gen3TwoColor) && !(CoolantDurationS > 0.0)))
        {
            throw new ArgumentOutOfRangeException(nameof(CoolantDurationS), "CoolantDurationS must be finite and nonnegative; it must be positive for cooled bottle Gen 2/3 (Gen 1 uncooled and Gen 4 closed-cycle Stirling carry no finite bottle).");
        }

        if (!NonNegative(SwirBlipNoiseCoefficientWm2) || !NonNegative(MwirBlipNoiseCoefficientWm2) || !NonNegative(NearUvBlipNoiseCoefficientWm2))
        {
            throw new ArgumentOutOfRangeException(nameof(SwirBlipNoiseCoefficientWm2), "BLIP shot-noise coefficients must be finite and nonnegative.");
        }

        if (!Positive(NearUvNoiseEquivalentIrradianceWm2))
        {
            throw new ArgumentOutOfRangeException(nameof(NearUvNoiseEquivalentIrradianceWm2), "Near-UV NEI must be finite and positive.");
        }

        if (!(FieldOfViewRad > 0.0 && FieldOfViewRad <= 0.5))
        {
            throw new ArgumentOutOfRangeException(nameof(FieldOfViewRad), "FieldOfViewRad must be in (0, 0.5] rad.");
        }

        if (!Positive(IfovRad) || IfovRad > FieldOfViewRad)
        {
            throw new ArgumentOutOfRangeException(nameof(IfovRad), "IfovRad must be finite, positive and not exceed the scan/tracking FOV.");
        }

        if (Kind == IrSeekerKind.Gen4Iir || HasNonDefaultIirFields)
        {
            if (Kind != IrSeekerKind.Gen4Iir)
            {
                throw new ArgumentOutOfRangeException(nameof(IirCapabilityFlags), "Gen 4 IIR capability flags and numeric knobs are only valid for Gen4Iir.");
            }

            if ((IirCapabilityFlags & ~SimCore.IirCapabilityFlags.DefinedMask) != 0)
            {
                throw new ArgumentOutOfRangeException(nameof(IirCapabilityFlags), "Undefined Gen 4 IIR capability flag bits.");
            }

            if (!(FpaUpdateHz >= 30.0 && FpaUpdateHz <= 60.0))
            {
                throw new ArgumentOutOfRangeException(nameof(FpaUpdateHz), "FpaUpdateHz must be in [30, 60] Hz.");
            }

            if (!Positive(SaturationIrradianceWm2))
            {
                throw new ArgumentOutOfRangeException(nameof(SaturationIrradianceWm2), "SaturationIrradianceWm2 must be finite and positive.");
            }

            if (!(NccBreakThreshold > 0.0 && NccBreakThreshold <= 1.0))
            {
                throw new ArgumentOutOfRangeException(nameof(NccBreakThreshold), "NccBreakThreshold must be in (0, 1].");
            }

            if (!(NccAdaptAlpha > 0.0 && NccAdaptAlpha <= 1.0))
            {
                throw new ArgumentOutOfRangeException(nameof(NccAdaptAlpha), "NccAdaptAlpha must be in (0, 1].");
            }

            if (!(VeilingGlareRadiusPx > 0.0 && VeilingGlareRadiusPx <= 64.0))
            {
                throw new ArgumentOutOfRangeException(nameof(VeilingGlareRadiusPx), "VeilingGlareRadiusPx must be in (0, 64].");
            }

            if (!(VeilingGlareExponent > 0.0 && VeilingGlareExponent <= 4.0))
            {
                throw new ArgumentOutOfRangeException(nameof(VeilingGlareExponent), "VeilingGlareExponent must be in (0, 4].");
            }

            if (!(AgcHeadroomRatio > 0.0 && AgcHeadroomRatio <= 1.0))
            {
                throw new ArgumentOutOfRangeException(nameof(AgcHeadroomRatio), "AgcHeadroomRatio must be in (0, 1].");
            }

            if (Kind == IrSeekerKind.Gen4Iir)
            {
                double expectedIfov = 2.0 * FieldOfViewRad / 64.0;
                if (Math.Abs(IfovRad - expectedIfov) > 1e-9 * Math.Max(1.0, expectedIfov))
                {
                    throw new ArgumentOutOfRangeException(nameof(IfovRad), "Gen 4 IIR IfovRad must equal the 64x64 pixel IFOV 2*FieldOfViewRad/64.");
                }
            }
        }

        if (!(GimbalLimitRad > 0.0 && GimbalLimitRad <= 1.5))
        {
            throw new ArgumentOutOfRangeException(nameof(GimbalLimitRad), "GimbalLimitRad must be in (0, 1.5] rad.");
        }

        if (!(MaxSlewRateRadps > 0.0 && MaxSlewRateRadps <= 6.283185307179586))
        {
            throw new ArgumentOutOfRangeException(nameof(MaxSlewRateRadps), "MaxSlewRateRadps must be in (0, 2*pi] rad/s.");
        }

        if (!(ReticleGainRadpsPerUnit > 0.0 && ReticleGainRadpsPerUnit <= 100.0))
        {
            throw new ArgumentOutOfRangeException(nameof(ReticleGainRadpsPerUnit), "ReticleGainRadpsPerUnit must be in (0, 100].");
        }

        if (!Positive(AcquisitionSnrThreshold) || !Positive(TrackSnrThreshold) || TrackSnrThreshold > AcquisitionSnrThreshold)
        {
            throw new ArgumentOutOfRangeException(nameof(AcquisitionSnrThreshold), "SNR thresholds must be finite, positive and TrackSnrThreshold must not exceed AcquisitionSnrThreshold.");
        }

        if (!(MaxLosRateRadps > 0.0 && MaxLosRateRadps <= 50.0))
        {
            throw new ArgumentOutOfRangeException(nameof(MaxLosRateRadps), "MaxLosRateRadps must be in (0, 50] rad/s.");
        }

        if (!(ReticleSpinHz > 0.0 && ReticleSpinHz <= 10000.0))
        {
            throw new ArgumentOutOfRangeException(nameof(ReticleSpinHz), "ReticleSpinHz must be in (0, 10000] Hz.");
        }

        if (!NonNegative(DeadZoneRadius) || !(LinearZoneRadius > DeadZoneRadius) || LinearZoneRadius > 1.0)
        {
            throw new ArgumentOutOfRangeException(nameof(DeadZoneRadius), "Reticle zone radii must satisfy 0 <= DeadZoneRadius < LinearZoneRadius <= 1.");
        }

        if (!Positive(IrccmBrightnessJumpEta))
        {
            throw new ArgumentOutOfRangeException(nameof(IrccmBrightnessJumpEta), "IrccmBrightnessJumpEta must be finite and positive.");
        }
        if (!(IrccmBrightnessBaselineTauS > 0.0 && IrccmBrightnessBaselineTauS <= 10.0))
        {
            throw new ArgumentOutOfRangeException(nameof(IrccmBrightnessBaselineTauS), "IrccmBrightnessBaselineTauS must be in (0, 10] s.");
        }

        if (!(IrccmBrightnessMinStepRatio >= 0.0 && IrccmBrightnessMinStepRatio <= 1.0))
        {
            throw new ArgumentOutOfRangeException(nameof(IrccmBrightnessMinStepRatio), "IrccmBrightnessMinStepRatio must be in [0, 1].");
        }

        if (!Positive(IrccmCentroidStepRad) || IrccmCentroidStepRad > 0.5)
        {
            throw new ArgumentOutOfRangeException(nameof(IrccmCentroidStepRad), "IrccmCentroidStepRad must be in (0, 0.5] rad.");
        }

        if (!(IrccmCoastMinS > 0.0) || !(IrccmCoastMaxS >= IrccmCoastMinS) || IrccmCoastMaxS > 60.0)
        {
            throw new ArgumentOutOfRangeException(nameof(IrccmCoastMinS), "Coast duration bounds must satisfy 0 < IrccmCoastMinS <= IrccmCoastMaxS <= 60 s.");
        }

        if (!(IrccmCoastDurationS > 0.0) || IrccmCoastDurationS > 60.0)
        {
            throw new ArgumentOutOfRangeException(nameof(IrccmCoastDurationS), "IrccmCoastDurationS must be finite and in (0, 60] s.");
        }

        if (!(IrccmNarrowGateRad > 0.0 && IrccmNarrowGateRad <= 0.5))
        {
            throw new ArgumentOutOfRangeException(nameof(IrccmNarrowGateRad), "IrccmNarrowGateRad must be in (0, 0.5] rad.");
        }

        if (!NonNegative(IrccmCoastRateDecayPerS) || IrccmCoastRateDecayPerS > 100.0)
        {
            throw new ArgumentOutOfRangeException(nameof(IrccmCoastRateDecayPerS), "IrccmCoastRateDecayPerS must be in [0, 100] 1/s.");
        }

        if (!NonNegative(IrccmLampFrequencyToleranceHz))
        {
            throw new ArgumentOutOfRangeException(nameof(IrccmLampFrequencyToleranceHz), "IrccmLampFrequencyToleranceHz must be finite and nonnegative.");
        }

        if (!Positive(TwoColorRatioThreshold))
        {
            throw new ArgumentOutOfRangeException(nameof(TwoColorRatioThreshold), "TwoColorRatioThreshold must be finite and positive.");
        }

        if (!(TwoColorNoiseFloorWm2 > 0.0))
        {
            throw new ArgumentOutOfRangeException(nameof(TwoColorNoiseFloorWm2), "TwoColorNoiseFloorWm2 must be finite and positive.");
        }

        if (!NonNegative(NearUvNegativeThresholdWm2))
        {
            throw new ArgumentOutOfRangeException(nameof(NearUvNegativeThresholdWm2), "NearUvNegativeThresholdWm2 must be finite and nonnegative.");
        }

        if (!NonNegative(NearUvDaylightThresholdWm2))
        {
            throw new ArgumentOutOfRangeException(nameof(NearUvDaylightThresholdWm2), "NearUvDaylightThresholdWm2 must be finite and nonnegative.");
        }

        if (!NonNegative(SunExclusionHalfAngleRad) || SunExclusionHalfAngleRad > Math.PI)
        {
            throw new ArgumentOutOfRangeException(nameof(SunExclusionHalfAngleRad), "SunExclusionHalfAngleRad must be in [0, pi] rad.");
        }

        if (!Positive(SunDazzleThresholdWm2))
        {
            throw new ArgumentOutOfRangeException(nameof(SunDazzleThresholdWm2), "SunDazzleThresholdWm2 must be finite and positive.");
        }

        if (!Positive(LaserDazzleThresholdWm2))
        {
            throw new ArgumentOutOfRangeException(nameof(LaserDazzleThresholdWm2), "LaserDazzleThresholdWm2 must be finite and positive.");
        }
    }

    private static bool Positive(double value) => double.IsFinite(value) && value > 0.0;
    private static bool NonNegative(double value) => double.IsFinite(value) && value >= 0.0;
}

/// <summary>
/// Complete value-type state of one IR seeker. <c>default(IrSeekerState)</c> is the pre-first-tick
/// state: every number is zero and the kernel treats a zero <see cref="GimbalDirBody"/> as "caged on
/// body +X, coolant not yet drawn". <see cref="IrSeekerKernel.InitializeState"/> returns the explicit
/// initial state. Every field participates in <see cref="IrSeekerKernel.WriteStateHash"/>.
/// </summary>
public readonly record struct IrSeekerState
{
    /// <summary>Tracking phase.</summary>
    public IrSeekerPhase Phase { get; init; }

    /// <summary>Signal-processing mode in use on the latest tick (None only before the first tick).</summary>
    public IrSeekerMode Mode { get; init; }

    /// <summary>Unit gimbal boresight direction in sensor body FRD; zero only in the default pre-first-tick state (interpreted as +X).</summary>
    public Vec3d GimbalDirBody { get; init; }

    /// <summary>Unit tracked line-of-sight direction in world ENU; zero when there is no track.</summary>
    public Vec3d LosDirWorld { get; init; }

    /// <summary>Emitted LOS-rate vector in world ENU, rad/s; zero when there is no track.</summary>
    public Vec3d LosRateWorldRadps { get; init; }

    /// <summary>Unit tracked centroid direction in sensor body FRD at the last tracked tick; zero when there is no track.</summary>
    public Vec3d TrackCentroidDirBody { get; init; }

    /// <summary>Last measured in-gate centroid error in normalised reticle coordinates: X = gimbal right, Y = gimbal down, Z = 0. Used for the centroid-jump IRCCM trigger.</summary>
    public Vec3d LastCentroidErrorRd { get; init; }

    /// <summary>Inertial gimbal rate memory held during an IRCCM coast, world rad/s.</summary>
    public Vec3d CoastRateMemoryWorldRadps { get; init; }

    /// <summary>World LOS direction recorded at the coast trigger.</summary>
    public Vec3d CoastAnchorLosDirWorld { get; init; }

    /// <summary>Remaining cryo-coolant endurance, s (0 for uncooled Gen 1 and after exhaustion).</summary>
    public double CoolantRemainingS { get; init; }

    /// <summary>True once the finite cryo-coolant bottle has been exhausted; NEI then degrades to the uncooled value.</summary>
    public bool CoolantExhausted { get; init; }

    /// <summary>Remaining gimbal rate-memory coast time, s; zero unless <see cref="Phase"/> is Coasting.</summary>
    public double CoastRemainingS { get; init; }

    /// <summary>Elapsed gimbal rate-memory coast time, s; zero unless <see cref="Phase"/> is Coasting.</summary>
    public double CoastElapsedS { get; init; }

    /// <summary>
    /// Remaining post-coast narrowed-gate hold, s. When a coast expires and the seeker reacquires
    /// inside the narrowed gate, the gate stays narrowed for <see cref="IrSeekerSpec.IrccmCoastMinS"/>
    /// seconds so a separated flare can drift out of the full IFOV before full-IFOV tracking resumes.
    /// Zero outside the hold; only non-zero while <see cref="Phase"/> is Locked.
    /// </summary>
    public double PostCoastHoldS { get; init; }

    /// <summary>Tracked reference energy baseline E_track(t^-), W/m^2: an EMA (time constant IrccmBrightnessBaselineTauS) of the tracked in-gate in-band irradiance. The brightness-jump trigger fires when the current in-gate energy exceeds IrccmBrightnessJumpEta times this baseline AND the raw-step excess relative to <see cref="TrackInstantIrradianceWm2"/> exceeds IrccmBrightnessMinStepRatio times this EMA-lag excess. Reset to the measured energy on acquisition/reacquisition.</summary>
    public double TrackIrradianceWm2 { get; init; }

    /// <summary>Raw tracked in-gate in-band irradiance E_track_raw(t^-) measured on the previous tracked tick, W/m^2 (not EMA-smoothed). Used by the brightness-jump abruptness guard: the raw one-tick step excess relative to this value must exceed IrccmBrightnessMinStepRatio times the EMA-lag excess. Reset to the measured energy on acquisition/reacquisition.</summary>
    public double TrackInstantIrradianceWm2 { get; init; }

    /// <summary>In-gate SNR measured on the last tracked tick.</summary>
    public double TrackSnr { get; init; }

    /// <summary>Accumulated time spent in the Locked phase, s.</summary>
    public double LockTimeS { get; init; }

    /// <summary>Simulation time of the latest tick, s.</summary>
    public double SimTimeS { get; init; }

    /// <summary>Integration step of the latest tick, s.</summary>
    public double LastDtS { get; init; }

    /// <summary>Number of ticks evaluated since initialization.</summary>
    public ulong TickCount { get; init; }

    /// <summary>Total number of IRCCM coast entries since initialization.</summary>
    public uint CoastTriggerCount { get; init; }

    /// <summary>
    /// Gen 4 imaging-FPA extension (template, blob tracks, PRNG, cadence, filters, inertial coast).
    /// Default/zero for Gen 1-3 seekers, whose hashed layout stays exactly the legacy 263 bytes.
    /// </summary>
    public Gen4IirState Iir { get; init; }
}

/// <summary>
/// Finite-only diagnostics of one <see cref="IrSeekerKernel.Evaluate"/> tick. Not part of the hashed
/// seeker state. Unless stated otherwise every field is zero/false when the corresponding measurement
/// is masked for the current kind/mode.
/// </summary>
public readonly record struct IrSeekerDiagnostics
{
    /// <summary>Signal-processing mode actually used on this tick.</summary>
    public IrSeekerMode Mode { get; init; }

    /// <summary>True when the seeker has a usable tone: phase is Locked or Coasting, and <c>estimate.Valid</c> is set.</summary>
    public bool Tone { get; init; }

    /// <summary>Aggregate in-gate SNR of the admitted signal used for acquisition / track decisions.</summary>
    public double Snr { get; init; }

    /// <summary>Positive MWIR (MWIR_Cont + MWIR_Plume) contrast irradiance of the dominant in-gate dwell, W/m^2. 0.0 for Gen 1 (masked).</summary>
    public double MwirIrradianceWm2 { get; init; }

    /// <summary>SWIR contrast irradiance of the dominant in-gate dwell, W/m^2 (signed for Gen 3; positive-part for Gen 1; 0.0 for Gen 2 where SWIR is masked).</summary>
    public double SwirIrradianceWm2 { get; init; }

    /// <summary>Signed Near-UV contrast irradiance of the dominant in-gate dwell, W/m^2 (negative for an aircraft silhouette, positive for an emitter); 0.0 outside Gen 3.</summary>
    public double NearUvContrastWm2 { get; init; }

    /// <summary>Two-colour ratio <c>E_MWIR / max(E_SWIR, eps)</c> of the dominant in-gate dwell for Gen 3; 0.0 for Gen 1/2 (not applicable).</summary>
    public double Ratio { get; init; }

    /// <summary>True when the bright sun lies inside the exclusion cone and the in-band sun irradiance is above threshold; the seeker refuses or breaks lock.</summary>
    public bool SunExcluded { get; init; }

    /// <summary>True when the phase on this tick is Coasting (gimbal rate memory held, narrowed dwell gate).</summary>
    public bool IrccmCoasting { get; init; }

    /// <summary>Remaining coast time, s (0 when not coasting).</summary>
    public double CoastRemainingS { get; init; }

    /// <summary>Detector read-noise NEI currently in effect: cooled/current NEI, or the uncooled NEI after coolant exhaustion, W/m^2.</summary>
    public double EffectiveNei { get; init; }

    /// <summary>Total in-band DIRCM on-dome irradiance from valid beams for the active passband, W/m^2.</summary>
    public double JamIrradianceWm2 { get; init; }

    /// <summary>Number of visible primitives inside the active gate (IFOV, or the narrowed dwell gate while coasting).</summary>
    public int PrimitivesInField { get; init; }

    /// <summary>Total admitted in-band irradiance used for SNR and centroiding on this tick, W/m^2.</summary>
    public double TrackedIrradianceWm2 { get; init; }

    /// <summary>Total reticle-frequency modulated arc-lamp in-band irradiance injected as a false vector on this tick, W/m^2 (0.0 outside Gen 1/2).</summary>
    public double LampPullIrradianceWm2 { get; init; }

    /// <summary>True when an in-band laser DIRCM beam at or above <see cref="IrSeekerSpec.LaserDazzleThresholdWm2"/> breaks lock (dazzle/saturation).</summary>
    public bool Dazzled { get; init; }

    /// <summary>True on the tick a coast was triggered by the brightness-jump branch.</summary>
    public bool IrccmBrightnessJump { get; init; }

    /// <summary>True on the tick a coast was triggered by the centroid-jump branch.</summary>
    public bool IrccmCentroidJump { get; init; }

    /// <summary>Measured centroid-error jump in radians on this tick (0 when no prior tracked centroid error exists).</summary>
    public double CentroidJumpRad { get; init; }

    /// <summary>Number of visible in-gate dwells rejected by the Gen 3 spectral / Near-UV sign gate on this tick.</summary>
    public int SpectralRejectedPrimitives { get; init; }

    /// <summary>Cumulative count of IRCCM coast entries since initialization.</summary>
    public uint CoastTriggerCount { get; init; }

    /// <summary>True when the gimbal was clamped at its mechanical deflection limit on this tick.</summary>
    public bool GimbalAtLimit { get; init; }

    /// <summary>True when the commanded gimbal rate magnitude exceeded <see cref="IrSeekerSpec.MaxSlewRateRadps"/> on this tick.</summary>
    public bool SlewSaturated { get; init; }

    // ------------------------------------------------------------------ Gen 4 imaging FPA (zero/false for Gen 1-3)

    /// <summary>True when this tick rasterized a new 64x64 FPA frame; false on cadence-skipped propagation ticks.</summary>
    public bool FrameUpdated { get; init; }

    /// <summary>Fraction of the 4,096 FPA pixels at or above E_sat after clamp.</summary>
    public double SaturationFraction { get; init; }

    /// <summary>True when the frame saturation fraction exceeded 0.60 on this tick.</summary>
    public bool SaturationBreak { get; init; }

    /// <summary>Last resolved-regime 9x9 silhouette NCC (0 when not evaluated).</summary>
    public double Ncc { get; init; }

    /// <summary>True when NCC was evaluated on this frame.</summary>
    public bool NccEvaluated { get; init; }

    /// <summary>True when a resolved NCC fell below NccBreakThreshold on this frame.</summary>
    public bool NccBreak { get; init; }

    /// <summary>Frame AGC integration-time gain (1.0 when inactive).</summary>
    public double AgcGainLin { get; init; }

    /// <summary>True when frame AGC compression was applied on this frame.</summary>
    public bool AgcActive { get; init; }

    /// <summary>Peak post-PSF, pre-noise frame flux in W/m^2.</summary>
    public double FramePeakFluxWm2 { get; init; }

    /// <summary>Selected target angular diameter theta in radians (0 when no target).</summary>
    public double OpticalAngularDiameterRad { get; init; }

    /// <summary>Selected target equivalent-area diameter in pixels (0 when no target).</summary>
    public double OpticalDiameterPx { get; init; }

    /// <summary>Filtered angular expansion rate theta-dot in radians/s (0 when unavailable).</summary>
    public double OpticalExpansionRateRadps { get; init; }

    /// <summary>Optical-expansion time-to-go estimate theta/theta-dot in seconds (0 when invalid).</summary>
    public double OpticalTgoS { get; init; }

    /// <summary>True when OpticalTgoS is a valid positive clamped estimate.</summary>
    public bool OpticalTgoValid { get; init; }

    /// <summary>True when the selected target is in the resolved regime (diameter >= 3.5 px).</summary>
    public bool ResolvedRegime { get; init; }

    /// <summary>Number of CCL blobs found on this frame (0..16).</summary>
    public int CclBlobCount { get; init; }

    /// <summary>True when the seeker is in live ImuIns inertial terminal coast.</summary>
    public bool InertialCoasting { get; init; }

    /// <summary>True on a tick where the gimbal is actively slaved toward the INS-predicted LOS.</summary>
    public bool GimbalSlavingActive { get; init; }

    /// <summary>True when inertial coast was entered because of pixel saturation.</summary>
    public bool InertialCoastBySaturation { get; init; }

    /// <summary>True when inertial coast was entered because of silhouette NCC correlation loss.</summary>
    public bool InertialCoastByNcc { get; init; }

    /// <summary>Cumulative lock breaks (Locked -> Lost) caused by saturation/NCC/SNR loss.</summary>
    public uint BreakLockCount { get; init; }

    /// <summary>Number of rasterized FPA frames since initialization.</summary>
    public ulong IirFrameCount { get; init; }

    /// <summary>Selected target pixel centroid U (0..63, 0 when no target).</summary>
    public double TargetCentroidU { get; init; }

    /// <summary>Selected target pixel centroid V (0..63, 0 when no target).</summary>
    public double TargetCentroidV { get; init; }

    /// <summary>Selected blob MWIR/SWIR ratio when DualBandSpectralGate is active (0 otherwise).</summary>
    public double SpectralRatio { get; init; }

    /// <summary>Number of coarse background-ray path queries (16 for the 4x4 coarse grid).</summary>
    public int BackgroundRayCount { get; init; }

    /// <summary>Number of in-FOV entity-cluster optical path queries (one per blind range group).</summary>
    public int ClusterPathQueryCount { get; init; }

    /// <summary>Peak causal in-band DIRCM veiling-glare halo irradiance added on this frame, W/m^2.</summary>
    public double VeilingGlarePeakWm2 { get; init; }

    /// <summary>Peak causal solar radial veiling-glare halo irradiance added on this frame, W/m^2.</summary>
    public double SunGlarePeakWm2 { get; init; }

    /// <summary>Closing speed published on the Gen 4 track this tick (0 when nominal).</summary>
    public double ClosingSpeedMps { get; init; }

    /// <summary>Closing-speed provenance published on the Gen 4 track this tick.</summary>
    public ClosingSpeedSource ClosingSpeedSource { get; init; }

    /// <summary>Robust frame median used by the Gen 4 local CCL threshold, W/m^2.</summary>
    public double FrameMedianWm2 { get; init; }

    /// <summary>Robust MAD-derived sigma used by the Gen 4 local CCL threshold, W/m^2.</summary>
    public double FrameMadSigmaWm2 { get; init; }

    /// <summary>Largest matched-filter SNR among Gen 4 CCL blobs on this frame.</summary>
    public double MaxBlobSnr { get; init; }

    /// <summary>Largest positive blob flux magnitude among Gen 4 CCL blobs on this frame, W/m^2.</summary>
    public double MaxBlobMagnitudeWm2 { get; init; }

    /// <summary>Pixel area of the largest-magnitude Gen 4 CCL blob on this frame.</summary>
    public int MaxBlobAreaPx { get; init; }

    /// <summary>Peak residual of the largest-magnitude Gen 4 CCL blob on this frame, W/m^2.</summary>
    public double MaxBlobPeakWm2 { get; init; }

    /// <summary>Signed positive CCL threshold level for the current Gen 4 frame, W/m^2.</summary>
    public double ThresholdLevelWm2 { get; init; }
}
