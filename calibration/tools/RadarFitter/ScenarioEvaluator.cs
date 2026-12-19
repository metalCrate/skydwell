using System;
using System.Collections.Generic;
using System.Globalization;
using SimCli;
using SimCore;
using SimCore.Contracts;

namespace RadarFitter;

/// <summary>Result for one anchor at one candidate radar configuration.</summary>
public sealed class AnchorResult
{
    /// <summary>
    /// Primary simulated metric: <c>range_m</c> for detection_range/firm_track_range, Pd for pd_at_range,
    /// position RMS in metres for track_rms_error.
    /// </summary>
    public double SimValue { get; init; }

    /// <summary>
    /// Unweighted squared out-of-bracket smoothing penalty (a pure function of the measured probability or
    /// fraction at the bracket edge); zero for in-bracket and normal results.
    /// </summary>
    public double AdditionalLoss { get; init; }

    /// <summary>Short diagnostic such as "below bracket", "above bracket" or "no track for 12/540 samples"; empty normally.</summary>
    public string Note { get; init; } = string.Empty;
}

/// <summary>Evaluation of every anchor in a fit specification at one candidate radar configuration.</summary>
public sealed class EvaluationResult
{
    /// <summary>Per-anchor results in the same order and count as <see cref="FitSpec.Anchors"/>.</summary>
    public IReadOnlyList<AnchorResult> Anchors { get; init; } = [];

    /// <summary>
    /// Sum over anchors of <c>weight * (residual^2 + AdditionalLoss)</c>, where <c>residual</c> is
    /// <see cref="FitAnchor.ComputeResidual"/>. Positive infinity if any simulated value or residual is non-finite.
    /// </summary>
    public double Loss { get; init; }

    /// <summary>True when every anchor produced a result that could be scored.</summary>
    public bool Valid { get; init; } = true;

    /// <summary>Diagnostic for an invalid evaluation; empty when <see cref="Valid"/> is true.</summary>
    public string Error { get; init; } = string.Empty;

    /// <summary>
    /// Number of anchor-level simulation batches executed, for diagnostics and tests: one per Pd evaluation
    /// at a range (pd_at_range: 1; detection_range: 2 bracket ends plus up to 14 bisection steps), one per
    /// firm-track fraction evaluation (firm_track_range: 2 bracket ends plus up to 12 bisection steps), and one
    /// per trajectory trial for track_rms_error.
    /// </summary>
    public int EvaluationsUsed { get; init; }
}

/// <summary>
/// Deterministic anchor runners for the RadarFitter calibration tool. Every anchor is measured by real
/// in-process SimCore simulations, never by a surrogate:
/// <list type="bullet">
/// <item><description><see cref="AnchorKind.PdAtRange"/> and <see cref="AnchorKind.DetectionRange"/> call the
/// direct-RF front end (<see cref="FrontEndReceiver.EvaluateRadarTargets"/>) on an emission produced by
/// <see cref="WaveformEmitter.Emit"/> for one nominal dwell at the authored geometry. The target RCS is
/// aspect-flat and pre-divided by the band resonance multiplier so the kernel sees exactly the anchor's RCS.</description></item>
/// <item><description><see cref="AnchorKind.FirmTrackRange"/> and <see cref="AnchorKind.TrackRmsError"/> run a
/// two-entity <see cref="SimWorld"/> (carrier airframe with the candidate radar mounted, plus a target
/// airframe) with real aperture scheduling, RF culling, front-end detection and tracker fusion.</description></item>
/// </list>
/// Seeding and common random numbers: trial <c>t</c> of anchor <c>a</c> always uses
/// <see cref="DeriveTrialSeed"/>(<c>spec.Seed</c>, <c>a</c>, <c>t</c>) as its seed, for every candidate radar and
/// every range step. Direct-RF anchors reseed the RNG for each range evaluation, so candidates see identical
/// draws at the same range. Closed-loop tracking anchors create a fresh <see cref="SimWorld"/> from the same
/// trial seed, but SimWorld consumes one persistent RNG stream whose draw count depends on candidate-dependent
/// early exits (minimum detectable signal, MLC notch, HPRF eclipsing, LPRF blind speed). Tracking-anchor seeds
/// are common across candidates, but realized draws are not guaranteed to stay aligned draw-for-draw when two
/// candidates take different early-exit paths; results are still deterministic for a fixed candidate and seed.
/// </summary>
public sealed class ScenarioEvaluator
{
    // ---------------------------------------------------------------------------------------------------------
    // Runner constants
    // ---------------------------------------------------------------------------------------------------------

    /// <summary>SimWorld tick length for the tracking anchors.</summary>
    private const double SimDt = 1.0 / 120.0;

    /// <summary>Tracker warm-up excluded from track_rms_error samples.</summary>
    private const double TrackWarmupS = 1.5;

    /// <summary>Absolute tolerance used only for tick/time boundary comparisons (never part of a result).</summary>
    private const double TimeEpsilon = 1.0e-9;

    /// <summary>Exact number of bisection steps for detection_range (the bracket halves 14 times).</summary>
    private const int DetectionBisectionSteps = 14;

    /// <summary>Exact number of bisection steps for firm_track_range.</summary>
    private const int FirmBisectionSteps = 12;

    /// <summary>Target entity capacity of the two-airframe anchor world (carrier, target, spare slots).</summary>
    private const int SimEntityCapacity = 8;

    /// <summary>Causal event ring capacity of the two-airframe anchor world.</summary>
    private const int SimEventCapacity = 256;

    /// <summary>Physical target length passed to the direct-RF target descriptor (metres).</summary>
    private const double TargetPhysicalLengthM = 15.0;

    // ---------------------------------------------------------------------------------------------------------
    // In-memory flight fixtures (no dependency on SimTests or on repository fixture files)
    // ---------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Standard atmosphere at sea-level origin with a light two-knot wind layer; deliberately tiny wind so
    /// the tracking anchors measure tracker response rather than atmospheric disturbance.
    /// </summary>
    private const string AtmosphereYaml = """
        role: atmosphere
        origin_altitude_m: 0
        seed: 42
        wind:
          - altitude_m: 0
            velocity: { x_mps: 0, y_mps: 0, z_mps: 0 }
          - altitude_m: 2000
            velocity: { x_mps: 0, y_mps: 0, z_mps: 0 }
        """;

    /// <summary>
    /// Synthetic FBW jet airframe used for both the radar carrier and the target in the SimWorld anchors.
    /// It is based on <c>configs/synthetic-airframe.yaml</c> (station aerodynamics) with heavier mass/inertia,
    /// a larger thrust and wing/tail areas and a fly-by-wire control system so that a 9-tonne aircraft can
    /// hold 250 m/s and sustain a 5 g level turn at 6 km altitude. Values are synthetic test data only.
    /// The RCS and sensor-mount sections are appended per role (see <see cref="CreateTargetAirframeYaml"/> and
    /// <see cref="CarrierAirframePack"/>). It uses the SimCore aerospace body convention (body +X nose,
    /// +Y right wing, +Z down) through <see cref="FrameRotation.BodyToWorld"/> in the spawn helpers.
    /// </summary>
    private const string JetAirframeYaml = """
        role: airframe
        meta:
          schema_version: 1
          status: draft
          sources: []
          estimates:
            - "Synthetic in-memory airframe fixture for RadarFitter tracking anchors; describes no real aircraft."
        mass_kg: 9000
        inertia: { x_kg_m2: 30000, y_kg_m2: 150000, z_kg_m2: 150000 }
        maximum_thrust_n: 90000
        right_wing:
          offset: { x_m: 0, y_m: 3, z_m: 0 }
          area_m2: 16
          lift_zero_lin: 0.25
          lift_slope_per_rad: 4.5
          drag_zero_lin: 0.03
          induced_drag_lin: 0.05
          incidence_limit_deg: 15
          control_limit_rad: 0.2
        horizontal_tail:
          offset: { x_m: -5, y_m: 0, z_m: 0 }
          area_m2: 6
          lift_zero_lin: 0
          lift_slope_per_rad: 3.0
          drag_zero_lin: 0.02
          induced_drag_lin: 0.05
          incidence_limit_rad: 0.25
          control_limit_rad: 0.3
        vertical_tail:
          offset: { x_m: -4, y_m: 0, z_m: -0.5 }
          area_m2: 3
          lift_zero_lin: 0
          lift_slope_per_rad: 2.8
          drag_zero_lin: 0.02
          induced_drag_lin: 0.05
          incidence_limit_rad: 0.25
          control_limit_rad: 0.2
        fuselage:
          offset: { x_m: 0, y_m: 0, z_m: 0 }
          area_m2: 1
          drag_zero_lin: 0.3
        control:
          mode: fbw
          actuators: { pitch_slew_rad_per_s: 4, roll_slew_rad_per_s: 8, yaw_slew_rad_per_s: 2 }
          damping: { pitch_s: 1.5, roll_s: 1.0, yaw_s: 0.8 }
          gain_schedule:
            - { dynamic_pressure_pa: 1000, gain_multiplier_lin: 1.0 }
            - { dynamic_pressure_pa: 10000, gain_multiplier_lin: 0.35 }
            - { dynamic_pressure_pa: 20000, gain_multiplier_lin: 0.15 }
            - { dynamic_pressure_pa: 40000, gain_multiplier_lin: 0.08 }
          load_factor: { maximum_lin: 9, minimum_lin: -3, knee_lin: 0.5, proportional_lin: 0.3, integral_per_s: 1.5 }
          angle_of_attack: { maximum_deg: 14, minimum_deg: -8, knee_lin: 0.2, gain_per_rad: 8 }
        """;

    /// <summary>
    /// Carrier role: RCS is irrelevant to its own radar and only kept valid; the radar is mounted at the
    /// airframe origin with an identity mount orientation so the radar body frame is the carrier body frame.
    /// </summary>
    private const string CarrierTailYaml = """
        rcs: { nose_m2: 1.0, beam_m2: 1.0, tail_m2: 1.0 }
        sensor_mounts:
          - kind: radar
            asset: radar.simdef
            offset_body_m: [0.0, 0.0, 0.0]
        """;

    /// <summary>Baked pack key of the candidate radar; must match the carrier's sensor-mount asset path.</summary>
    private const string RadarPackKey = "radar.simdef";

    private const string CarrierPackKey = "carrier.simdef";

    private const string TargetPackKey = "target.simdef";

    private const string AirPackKey = "air.simdef";

    // ---------------------------------------------------------------------------------------------------------
    // Flight-control constants for the synthetic jet fixture (see RunTrackRmsTrial for the control laws)
    // ---------------------------------------------------------------------------------------------------------

    /// <summary>Load-factor ceiling of the FBW fixture; must match <c>load_factor.maximum_lin</c> above.</summary>
    private const double JetMaximumLoadFactor = 9.0;

    /// <summary>Baseline throttle that roughly matches cruise drag at 250 m/s and 6 km altitude.</summary>
    private const double JetThrottleBase = 0.5;

    /// <summary>Proportional speed-hold gain (throttle per m/s of speed error) applied to both airframes.</summary>
    private const double JetThrottleGain = 0.08;

    /// <summary>Proportional bank-angle gain (normalised roll command per radian of bank error).</summary>
    private const double BankProportionalGain = 1.0;

    /// <summary>Roll-rate damping gain added to the FBW roll channel (normalised roll command per rad/s).</summary>
    private const double BankRateDamping = 0.35;

    private const double RollCommandLimit = 1.0;

    private const double ThrottleMinimum = 0.05;

    private const double ThrottleMaximum = 1.0;

    private static readonly byte[] AtmospherePack = ConfigBaker.Bake(AtmosphereYaml);

    private static readonly byte[] CarrierAirframePack = ConfigBaker.Bake(JetAirframeYaml + "\n" + CarrierTailYaml);

    // ---------------------------------------------------------------------------------------------------------
    // Instance state: immutable spec plus precomputed CRN trial seeds per anchor.
    // ---------------------------------------------------------------------------------------------------------

    private readonly FitSpec spec;

    /// <summary>Per-anchor trial seeds: <c>trialSeeds[anchors[index]][trial]</c>.</summary>
    private readonly ulong[][] trialSeeds;

    /// <summary>Creates an evaluator for a fit specification. Validates the runner arguments and precomputes CRN seeds.</summary>
    /// <param name="spec">Fit specification; its anchors, trials and seed are read once and never mutated here.</param>
    /// <exception cref="ArgumentNullException"><paramref name="spec"/> is null.</exception>
    /// <exception cref="ArgumentException">The spec has no usable anchors, a null anchor, or an anchor with invalid runner arguments.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><c>spec.Trials</c> is less than one.</exception>
    public ScenarioEvaluator(FitSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        if (spec.Trials < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(spec), "spec.Trials must be at least 1.");
        }

        if (spec.Anchors is null)
        {
            throw new ArgumentException("spec.Anchors must not be null.", nameof(spec));
        }

        int anchorCount = spec.Anchors.Count;
        var seeds = new ulong[anchorCount][];
        for (int anchorIndex = 0; anchorIndex < anchorCount; anchorIndex++)
        {
            FitAnchor anchor = spec.Anchors[anchorIndex]
                ?? throw new ArgumentException($"spec.Anchors[{anchorIndex}] is null.", nameof(spec));
            ValidateAnchor(anchor, anchorIndex);
            var anchorSeeds = new ulong[spec.Trials];
            for (int trialIndex = 0; trialIndex < anchorSeeds.Length; trialIndex++)
            {
                anchorSeeds[trialIndex] = DeriveTrialSeed(spec.Seed, anchorIndex, trialIndex);
            }

            seeds[anchorIndex] = anchorSeeds;
        }

        this.spec = spec;
        trialSeeds = seeds;
    }

    /// <summary>Evaluates every anchor in the specification, in order, for one candidate radar.</summary>
    /// <param name="radar">Validated, baked candidate radar.</param>
    /// <returns>The per-anchor results and the weighted squared loss.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="radar"/> is null.</exception>
    public EvaluationResult Evaluate(CandidateRadar radar)
    {
        ArgumentNullException.ThrowIfNull(radar);
        int anchorCount = spec.Anchors.Count;
        var results = new AnchorResult[anchorCount];
        int evaluations = 0;
        double loss = 0.0;
        bool finite = true;
        for (int anchorIndex = 0; anchorIndex < anchorCount; anchorIndex++)
        {
            FitAnchor anchor = spec.Anchors[anchorIndex];
            AnchorResult result = EvaluateAnchorCore(radar, anchor, anchorIndex, ref evaluations);
            results[anchorIndex] = result;

            // residual = (sim - target)/tolerance for equality, one-sided clamped normalised error for
            // bounds; both are non-finite when SimValue is non-finite. A non-finite term makes the whole
            // loss +infinity (a candidate that cannot be scored is never preferred by the optimizer).
            double residual = anchor.ComputeResidual(result.SimValue);
            double additional = result.AdditionalLoss;
            double contribution = anchor.Weight * ((residual * residual) + additional);
            if (!IsFinite(contribution))
            {
                finite = false;
            }
            else if (finite)
            {
                loss += contribution;
            }
        }

        if (!finite || !double.IsFinite(loss))
        {
            loss = double.PositiveInfinity;
        }

        return new EvaluationResult
        {
            Anchors = Array.AsReadOnly(results),
            Loss = loss,
            Valid = true,
            Error = string.Empty,
            EvaluationsUsed = evaluations,
        };
    }

    /// <summary>Evaluates a single anchor at one candidate radar; the same runner that <see cref="Evaluate"/> uses.</summary>
    /// <param name="radar">Validated, baked candidate radar.</param>
    /// <param name="anchor">Anchor description (normally one of <c>spec.Anchors</c>).</param>
    /// <param name="anchorIndex">Zero-based anchor index used for CRN seed derivation.</param>
    /// <returns>The anchor result.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="radar"/> or <paramref name="anchor"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="anchorIndex"/> is negative.</exception>
    /// <exception cref="ArgumentException">The anchor has invalid runner arguments.</exception>
    public AnchorResult EvaluateAnchor(CandidateRadar radar, FitAnchor anchor, int anchorIndex)
    {
        ArgumentNullException.ThrowIfNull(radar);
        ArgumentNullException.ThrowIfNull(anchor);
        if (anchorIndex < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(anchorIndex), "anchorIndex must be non-negative.");
        }

        ValidateAnchor(anchor, anchorIndex);
        int evaluations = 0;
        return EvaluateAnchorCore(radar, anchor, anchorIndex, ref evaluations);
    }

    /// <summary>
    /// Deterministic common-random-number seed for one trial of one anchor: a SplitMix64 finalizer applied to
    /// a pure mix of the spec seed, the anchor index and the trial index. Every candidate radar and every
    /// range step of the same anchor uses the identical seed sequence.
    /// </summary>
    /// <param name="specSeed">Spec seed (<c>spec.Seed</c>).</param>
    /// <param name="anchorIndex">Zero-based anchor index in <c>spec.Anchors</c>.</param>
    /// <param name="trialIndex">Zero-based trial index.</param>
    /// <returns>The 64-bit trial seed.</returns>
    public static ulong DeriveTrialSeed(ulong specSeed, int anchorIndex, int trialIndex)
    {
        unchecked
        {
            // Cast through uint so negative indices (never expected) still map to distinct, stable inputs.
            ulong anchorKey = (ulong)(uint)anchorIndex + 1UL;
            ulong trialKey = (ulong)(uint)trialIndex + 1UL;
            ulong state = specSeed ^ (0xD1B54A32D192ED03UL * anchorKey) ^ (0x94D049BB133111EBUL * trialKey);
            return new SplitMix64(state).NextUInt64();
        }
    }

    // =========================================================================================================
    // Anchor dispatch
    // =========================================================================================================

    private AnchorResult EvaluateAnchorCore(CandidateRadar radar, FitAnchor anchor, int anchorIndex, ref int evaluations)
    {
        (AnchorResult result, int used) = anchor.Kind switch
        {
            AnchorKind.DetectionRange => EvaluateDetectionRange(radar, anchor, anchorIndex),
            AnchorKind.PdAtRange => EvaluatePdAtRange(radar, anchor, anchorIndex),
            AnchorKind.FirmTrackRange => EvaluateFirmTrackRange(radar, anchor, anchorIndex),
            AnchorKind.TrackRmsError => EvaluateTrackRmsError(radar, anchor, anchorIndex),
            _ => throw new ArgumentException($"unsupported anchor kind '{anchor.Kind}'", nameof(anchor)),
        };
        evaluations += used;
        return result;
    }

    /// <summary>Returns the precomputed trial seeds for an anchor index, deriving them on demand for indices outside the spec.</summary>
    private ulong[] TrialSeedsFor(int anchorIndex)
    {
        if ((uint)anchorIndex < (uint)trialSeeds.Length)
        {
            return trialSeeds[anchorIndex];
        }

        var derived = new ulong[spec.Trials];
        for (int trialIndex = 0; trialIndex < derived.Length; trialIndex++)
        {
            derived[trialIndex] = DeriveTrialSeed(spec.Seed, anchorIndex, trialIndex);
        }

        return derived;
    }

    // =========================================================================================================
    // Argument validation (the loader normally catches these first; in-memory specs are checked here too)
    // =========================================================================================================

    private static void ValidateAnchor(FitAnchor anchor, int anchorIndex)
    {
        string where = string.Create(CultureInfo.InvariantCulture, $"spec.Anchors[{anchorIndex}] ('{anchor.Id}')");
        if (!Enum.IsDefined(anchor.Kind))
        {
            throw new ArgumentException($"{where}: unknown anchor kind.", nameof(anchor));
        }

        if (!Enum.IsDefined(anchor.RadarMode))
        {
            throw new ArgumentException($"{where}: radar_mode is not a defined RfRadarMode.", nameof(anchor));
        }

        if (!Enum.IsDefined(anchor.Geometry))
        {
            throw new ArgumentException($"{where}: geometry is not a defined RadarGeometry.", nameof(anchor));
        }

        if (anchor.PrfRegime.HasValue && !Enum.IsDefined(anchor.PrfRegime.Value))
        {
            throw new ArgumentException($"{where}: prf_regime override is not a defined RfPrfRegime.", nameof(anchor));
        }

        if (!double.IsFinite(anchor.RadarAltM) || anchor.RadarAltM < 0.0 || !double.IsFinite(anchor.TargetAltM) || anchor.TargetAltM < 0.0)
        {
            throw new ArgumentException($"{where}: radar and target altitudes must be finite and non-negative.", nameof(anchor));
        }

        if (!double.IsFinite(anchor.TargetRcsM2) || anchor.TargetRcsM2 <= 0.0)
        {
            throw new ArgumentException($"{where}: target_rcs_m2 must be finite and positive.", nameof(anchor));
        }

        if (!double.IsFinite(anchor.TargetSpeedMps) || anchor.TargetSpeedMps <= 0.0)
        {
            throw new ArgumentException($"{where}: target_speed_mps must be finite and positive.", nameof(anchor));
        }

        if (!double.IsFinite(anchor.TargetAspectDeg))
        {
            throw new ArgumentException($"{where}: target_aspect_deg must be finite.", nameof(anchor));
        }

        if (anchor.SwerlingCase > 4)
        {
            throw new ArgumentException($"{where}: swerling_case must be in [0, 4].", nameof(anchor));
        }

        if (!double.IsFinite(anchor.Weight) || anchor.Weight <= 0.0)
        {
            throw new ArgumentException($"{where}: weight must be finite and positive.", nameof(anchor));
        }

        if (!double.IsFinite(anchor.Tolerance) || anchor.Tolerance <= 0.0)
        {
            throw new ArgumentException($"{where}: tolerance must be finite and positive.", nameof(anchor));
        }

        switch (anchor.Kind)
        {
            case AnchorKind.DetectionRange:
                if (!anchor.TargetPd.HasValue || !double.IsFinite(anchor.TargetPd.Value) || anchor.TargetPd.Value <= 0.0 || anchor.TargetPd.Value >= 1.0)
                {
                    throw new ArgumentException($"{where}: detection_range requires target_pd in (0, 1).", nameof(anchor));
                }

                RequireRangeBracket(anchor, where);
                break;

            case AnchorKind.PdAtRange:
                if (!anchor.RangeM.HasValue || !double.IsFinite(anchor.RangeM.Value) || anchor.RangeM.Value <= 0.0)
                {
                    throw new ArgumentException($"{where}: pd_at_range requires a finite, positive range_m.", nameof(anchor));
                }

                break;

            case AnchorKind.FirmTrackRange:
                RequireRangeBracket(anchor, where);
                if (!anchor.MaxScanTimeS.HasValue || !double.IsFinite(anchor.MaxScanTimeS.Value) || anchor.MaxScanTimeS.Value <= 0.0)
                {
                    throw new ArgumentException($"{where}: firm_track_range requires a finite, positive max_scan_time_s.", nameof(anchor));
                }

                if (!anchor.RequiredFirmFraction.HasValue || !double.IsFinite(anchor.RequiredFirmFraction.Value) ||
                    anchor.RequiredFirmFraction.Value <= 0.0 || anchor.RequiredFirmFraction.Value > 1.0)
                {
                    throw new ArgumentException($"{where}: firm_track_range requires required_firm_fraction in (0, 1].", nameof(anchor));
                }

                break;

            case AnchorKind.TrackRmsError:
                if (!anchor.RangeM.HasValue || !double.IsFinite(anchor.RangeM.Value) || anchor.RangeM.Value <= 0.0)
                {
                    throw new ArgumentException($"{where}: track_rms_error requires a finite, positive range_m.", nameof(anchor));
                }

                if (!anchor.TargetManeuverG.HasValue || !double.IsFinite(anchor.TargetManeuverG.Value) || anchor.TargetManeuverG.Value < 0.0)
                {
                    throw new ArgumentException($"{where}: track_rms_error requires target_maneuver_g to be finite and non-negative.", nameof(anchor));
                }

                if (!anchor.DurationS.HasValue || !double.IsFinite(anchor.DurationS.Value) || anchor.DurationS.Value <= TrackWarmupS)
                {
                    throw new ArgumentException($"{where}: track_rms_error requires duration_s greater than the 1.5 s warm-up.", nameof(anchor));
                }

                break;

            default:
                throw new ArgumentException($"{where}: unsupported anchor kind.", nameof(anchor));
        }
    }

    private static void RequireRangeBracket(FitAnchor anchor, string where)
    {
        if (!anchor.RangeMinM.HasValue || !double.IsFinite(anchor.RangeMinM.Value) || anchor.RangeMinM.Value <= 0.0)
        {
            throw new ArgumentException($"{where}: range_min_m must be finite and positive.", nameof(anchor));
        }

        if (!anchor.RangeMaxM.HasValue || !double.IsFinite(anchor.RangeMaxM.Value) || anchor.RangeMaxM.Value <= anchor.RangeMinM.Value)
        {
            throw new ArgumentException($"{where}: range_max_m must be finite and greater than range_min_m.", nameof(anchor));
        }
    }

    // =========================================================================================================
    // Direct-RF runner: pd_at_range and detection_range
    // =========================================================================================================

    /// <summary>Everything the direct-RF Pd runner needs for one anchor, resolved from the candidate radar once.</summary>
    private sealed class DirectRfPlan
    {
        public required EntityHandle TargetHandle { get; init; }

        public required EntityHandle EmitterHandle { get; init; }

        public required ApertureConfig Aperture { get; init; }

        public required WaveformConfig Waveform { get; init; }

        public required RfReceiverSpec Receiver { get; init; }

        public required FrontEndConfig FrontEnd { get; init; }

        public required RfRadarMode Mode { get; init; }

        public required Vec3d RadarPosM { get; init; }

        public required Vec3d TargetVelocityMps { get; init; }

        public required Quatd TargetBodyToWorld { get; init; }

        public required RcsProfile TargetRcs { get; init; }

        public required byte SwerlingCase { get; init; }

        public required double TargetAltM { get; init; }

        /// <summary>Single reusable target descriptor array; its position is rewritten for every range.</summary>
        public required RfTargetDescriptor[] Targets { get; init; }
    }

    private static ResolvedRadarProfile ResolveProfile(CandidateRadar radar, FitAnchor anchor) =>
        radar.Definition.ResolveProfile(anchor.RadarMode, anchor.PrfRegime.HasValue, anchor.PrfRegime ?? default);

    /// <summary>
    /// Builds the direct-RF plan: radar at (0, 0, radar_alt_m), target at (range, 0, target_alt_m) with velocity
    /// <c>speed * (-cos(aspect), sin(aspect), 0)</c> (aspect 0 = head-on toward the radar, 90 = beaming,
    /// 180 = tail-chase) and a world-Z heading quaternion matching the SimTests direct-RF usage. The target RCS
    /// profile is aspect-flat with nose = beam = tail = anchor RCS / band resonance multiplier, so
    /// <see cref="RfMath.QueryRcsM2"/> returns exactly the anchor RCS at any aspect.
    /// </summary>
    private static DirectRfPlan CreateDirectRfPlan(CandidateRadar radar, FitAnchor anchor)
    {
        RadarDefinition definition = radar.Definition;
        ResolvedRadarProfile profile = ResolveProfile(radar, anchor);
        double aspectRad = anchor.TargetAspectDeg * (Math.PI / 180.0);
        double speed = anchor.TargetSpeedMps;
        var velocity = new Vec3d(-speed * Math.Cos(aspectRad), speed * Math.Sin(aspectRad), 0.0);
        double heading = Math.Atan2(velocity.Y, velocity.X);
        var bodyToWorld = new Quatd(0.0, 0.0, Math.Sin(heading * 0.5), Math.Cos(heading * 0.5));
        double bandedRcs = anchor.TargetRcsM2 / BandResonanceMultiplier(profile.Waveform.Band);
        var rcs = new RcsProfile { NoseRcsM2 = bandedRcs, BeamRcsM2 = bandedRcs, TailRcsM2 = bandedRcs };
        FrontEndConfig frontEnd = profile.FrontEnd;
        if (anchor.Geometry == RadarGeometry.LookUp)
        {
            // No ground return can enter a look-up geometry; zero the authored look-down clutter reflectivity.
            frontEnd = frontEnd with { LookDownClutterSigma0Lin = 0.0 };
        }

        return new DirectRfPlan
        {
            TargetHandle = EntityHandle.Create(1, 1),
            EmitterHandle = EntityHandle.Create(2, 1),
            Aperture = definition.Aperture,
            Waveform = profile.Waveform,
            Receiver = profile.Receiver,
            FrontEnd = frontEnd,
            Mode = anchor.RadarMode,
            RadarPosM = new Vec3d(0.0, 0.0, anchor.RadarAltM),
            TargetVelocityMps = velocity,
            TargetBodyToWorld = bodyToWorld,
            TargetRcs = rcs,
            SwerlingCase = anchor.SwerlingCase,
            TargetAltM = anchor.TargetAltM,
            Targets = new RfTargetDescriptor[1],
        };
    }

    /// <summary>
    /// Measured detection probability at one range: <c>spec.Trials</c> CRN trials, each building one nominal
    /// dwell/emission toward the target and calling the real front-end receiver. A trial is a detection when
    /// the receiver returns at least one detection for the single target. The RNG is reseeded from the trial
    /// seed for every call, so the result at a range depends only on (candidate, anchor, range).
    /// </summary>
    private static double EvaluatePd(DirectRfPlan plan, double rangeM, ulong[] trialSeeds)
    {
        Vec3d radarPos = plan.RadarPosM;
        var targetPos = new Vec3d(rangeM, 0.0, plan.TargetAltM);
        Vec3d beamDirection = Normalize(Subtract(targetPos, radarPos));
        ApertureConfig aperture = plan.Aperture;
        WaveformConfig waveform = plan.Waveform;
        double dwellS = plan.Mode == RfRadarMode.Ram ? aperture.RamDwellS : aperture.NominalDwellS;
        var dwell = new ScheduledDwell
        {
            Target = plan.TargetHandle,
            Mode = plan.Mode,
            BeamDirectionWorld = beamDirection,
            AzimuthLocalRad = 0.0,
            ElevationLocalRad = 0.0,
            DwellS = dwellS,
            AllocatedTrFraction = 1.0,
            EffectiveGainLin = aperture.Antenna.MainlobeGainLin,
            ScheduleStep = 0,
            BeamwidthScale = 1.0,
        };
        WaveformEmitter.Emit(in aperture, in waveform, in dwell, plan.EmitterHandle, radarPos, default, out RfEmission emission);

        RfTargetDescriptor[] targets = plan.Targets;
        targets[0] = new RfTargetDescriptor
        {
            Target = plan.TargetHandle,
            PositionM = targetPos,
            VelocityMps = plan.TargetVelocityMps,
            BodyToWorld = plan.TargetBodyToWorld,
            Rcs = plan.TargetRcs,
            PhysicalLengthM = TargetPhysicalLengthM,
            SwerlingCase = plan.SwerlingCase,
            PropulsionKind = RfTargetPropulsionKind.Jet,
        };

        FrontEndConfig frontEnd = plan.FrontEnd;
        RfReceiverSpec receiver = plan.Receiver;
        RfRadarMode mode = plan.Mode;
        int detected = 0;
        Span<RfDetection> detections = stackalloc RfDetection[1];
        for (int trial = 0; trial < trialSeeds.Length; trial++)
        {
            var rng = Xoroshiro128Plus.FromSeed(trialSeeds[trial]);
            int count = FrontEndReceiver.EvaluateRadarTargets(
                targets,
                ReadOnlySpan<RfEmission>.Empty,
                in emission,
                in receiver,
                in frontEnd,
                radarPos,
                default,
                beamDirection,
                0.0,
                mode,
                ref rng,
                detections);
            if (count > 0)
            {
                detected++;
            }
        }

        return detected / (double)trialSeeds.Length;
    }

    private (AnchorResult Result, int Evaluations) EvaluatePdAtRange(CandidateRadar radar, FitAnchor anchor, int anchorIndex)
    {
        DirectRfPlan plan = CreateDirectRfPlan(radar, anchor);
        double pd = EvaluatePd(plan, anchor.RangeM!.Value, TrialSeedsFor(anchorIndex));
        return (new AnchorResult { SimValue = pd, AdditionalLoss = 0.0, Note = string.Empty }, 1);
    }

    /// <summary>
    /// detection_range: bracket the Pd crossing of <c>target_pd</c> on [range_min_m, range_max_m]. Both ends are
    /// measured with all trials first. If Pd(range_min) is already below target the crossing lies below the
    /// bracket: SimValue = range_min_m and the shortfall is penalised by ((target - Pd(min)) / target)^2. If
    /// Pd(range_max) still meets the target the crossing lies above the bracket: SimValue = range_max_m and the
    /// excess is penalised by ((Pd(max) - target) / (1 - target))^2. Otherwise exactly 14 bisection steps are
    /// run, keeping the low side that still meets target_pd and reporting the midpoint of the final bracket
    /// with zero AdditionalLoss. This treats empirical Pd(R) as monotonically non-increasing in range; that is
    /// the expected trend for a fixed trial seed set, but SimCore's HPRF eclipsing, LPRF blind-speed notches and
    /// MLC/notch effects can make Pd(R) non-monotone. On such radars bisection returns one crossing found by
    /// the low-side rule, not a guaranteed maximum detection range. Use pd_at_range to probe those features.
    /// </summary>
    private (AnchorResult Result, int Evaluations) EvaluateDetectionRange(CandidateRadar radar, FitAnchor anchor, int anchorIndex)
    {
        DirectRfPlan plan = CreateDirectRfPlan(radar, anchor);
        ulong[] seeds = TrialSeedsFor(anchorIndex);
        double targetPd = anchor.TargetPd!.Value;
        double minRange = anchor.RangeMinM!.Value;
        double maxRange = anchor.RangeMaxM!.Value;

        double pdMin = EvaluatePd(plan, minRange, seeds);
        double pdMax = EvaluatePd(plan, maxRange, seeds);
        int evaluations = 2;
        if (pdMin < targetPd)
        {
            double shortfall = (targetPd - pdMin) / targetPd;
            return (new AnchorResult
            {
                SimValue = minRange,
                AdditionalLoss = shortfall * shortfall,
                Note = "below bracket",
            }, evaluations);
        }

        if (pdMax >= targetPd)
        {
            double excess = (pdMax - targetPd) / (1.0 - targetPd);
            return (new AnchorResult
            {
                SimValue = maxRange,
                AdditionalLoss = excess * excess,
                Note = "above bracket",
            }, evaluations);
        }

        double lo = minRange;
        double hi = maxRange;
        for (int step = 0; step < DetectionBisectionSteps; step++)
        {
            double mid = 0.5 * (lo + hi);
            double pd = EvaluatePd(plan, mid, seeds);
            evaluations++;
            if (pd >= targetPd)
            {
                lo = mid;
            }
            else
            {
                hi = mid;
            }
        }

        return (new AnchorResult
        {
            SimValue = 0.5 * (lo + hi),
            AdditionalLoss = 0.0,
            Note = string.Empty,
        }, evaluations);
    }

    // =========================================================================================================
    // SimWorld tracking runners: shared fixtures, geometry and command helpers
    // =========================================================================================================

    /// <summary>Initial two-aircraft state for one SimWorld tracking simulation.</summary>
    private readonly record struct SimStartStates(
        Vec3d CarrierPos, Vec3d CarrierVel, Quatd CarrierQuat,
        Vec3d TargetPos, Vec3d TargetVel, Quatd TargetQuat);

    /// <summary>
    /// Builds the four-pack asset set for a tracking anchor: the candidate radar pack, the fixed carrier
    /// airframe (radar mounted at the origin) and atmosphere fixtures, and a target airframe whose aspect-flat
    /// RCS is <c>anchor.TargetRcsM2 / BandResonanceMultiplier(band)</c>. SimWorld describes target airframes
    /// with the fixed Swerling-1 RCS profile and applies the band resonance multiplier inside
    /// <see cref="RfMath.QueryRcsM2"/>, so the effective RCS seen by the radar is exactly <c>anchor.TargetRcsM2</c>.
    /// The band comes from the radar profile resolved for the anchor's mode and optional PRF override (the same
    /// profile the radar emits with in SimWorld for the base-profile cold-war radar).
    /// </summary>
    private static SimDefSet BuildSimAssets(CandidateRadar radar, FitAnchor anchor)
    {
        ResolvedRadarProfile profile = ResolveProfile(radar, anchor);
        double resonance = BandResonanceMultiplier(profile.Waveform.Band);
        double targetRcsM2 = anchor.TargetRcsM2 / resonance;
        byte[] targetPack = ConfigBaker.Bake(CreateTargetAirframeYaml(targetRcsM2));
        var packs = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal)
        {
            [RadarPackKey] = radar.Pack,
            [CarrierPackKey] = CarrierAirframePack,
            [TargetPackKey] = targetPack,
            [AirPackKey] = AtmospherePack,
        };
        SimDefSet assets = SimDef.Load(packs);
        assets.VerifySensorMounts();
        return assets;
    }

    private static string CreateTargetAirframeYaml(double targetRcsM2)
    {
        string rcsText = targetRcsM2.ToString("R", CultureInfo.InvariantCulture);
        return JetAirframeYaml + "\nrcs: { nose_m2: " + rcsText + ", beam_m2: " + rcsText + ", tail_m2: " + rcsText + " }";
    }

    /// <summary>
    /// Builds the start states for a tracking anchor at a given initial range. The carrier flies along world
    /// +X with body +X along the velocity heading; the target starts at (range, 0, target_alt) with velocity
    /// <c>speed * (-cos(aspect), sin(aspect), 0)</c>, i.e. aspect 0 flies head-on toward the radar and aspect
    /// 90 beams across it. Both attitudes are true aerospace body-to-world rotations
    /// (<see cref="FrameRotation.BodyToWorld"/>: body +X nose, +Y right wing, +Z down), which is what the
    /// SimCore station-aerodynamics and FBW lift law expect for the aircraft to fly lift-up rather than
    /// lift-down. (The direct-RF descriptors use the simpler world-Z heading quaternion, which is equivalent
    /// for the aspect-flat RCS.)
    /// </summary>
    private static SimStartStates CreateStartStates(FitAnchor anchor, double rangeM)
    {
        double aspectRad = anchor.TargetAspectDeg * (Math.PI / 180.0);
        double speed = anchor.TargetSpeedMps;
        var carrierPos = new Vec3d(0.0, 0.0, anchor.RadarAltM);
        var carrierVel = new Vec3d(speed, 0.0, 0.0);
        Quatd carrierQuat = HeadingQuatAerospace(0.0);
        var targetPos = new Vec3d(rangeM, 0.0, anchor.TargetAltM);
        var targetVel = new Vec3d(-speed * Math.Cos(aspectRad), speed * Math.Sin(aspectRad), 0.0);
        double targetHeading = Math.Atan2(targetVel.Y, targetVel.X);
        return new SimStartStates(carrierPos, carrierVel, carrierQuat, targetPos, targetVel, HeadingQuatAerospace(targetHeading));
    }

    /// <summary>Body-to-world rotation for a level aircraft whose nose points along world heading <paramref name="headingRad"/> (radians from +X toward +Y) with body +Z pointing down.</summary>
    private static Quatd HeadingQuatAerospace(double headingRad) =>
        FrameRotation.BodyToWorld((Math.PI * 0.5) - headingRad, 0.0, 0.0);

    /// <summary>
    /// Initial radar command. Raster modes (RWS/VS/TWS) keep the authored search behaviour: centre azimuth and
    /// elevation zero, so the mechanical/electronic raster scans its field of regard as authored. Track-only
    /// cue modes (STT/SAM/ACM/RAM) have no raster to search with, so for the tracking anchors their fixed cue
    /// is pointed at the target's initial line of sight, expressed in the radar (carrier body) frame:
    /// az = atan2(local +Y, local +X), el = atan2(local +Z, horizontal), matching ApertureScheduler.
    /// </summary>
    private static RadarCommand CreateInitialCommand(FitAnchor anchor, in SimStartStates start)
    {
        double azimuth = 0.0;
        double elevation = 0.0;
        if (IsCueOnlyMode(anchor.RadarMode))
        {
            (azimuth, elevation) = ComputeCueAngles(start.CarrierPos, start.CarrierQuat, start.TargetPos);
        }

        return new RadarCommand
        {
            PowerOn = true,
            Mode = anchor.RadarMode,
            OverridePrfRegime = anchor.PrfRegime.HasValue,
            PrfRegime = anchor.PrfRegime ?? default,
            AzimuthCenterRad = azimuth,
            ElevationTiltRad = elevation,
        };
    }

    private static bool IsCueOnlyMode(RfRadarMode mode) =>
        mode is RfRadarMode.Stt or RfRadarMode.Sam or RfRadarMode.Acm or RfRadarMode.Ram;

    /// <summary>Line-of-sight angles to a world point in the radar body frame (the same convention as ApertureScheduler.ComputeLocalAngles).</summary>
    private static (double AzimuthRad, double ElevationRad) ComputeCueAngles(Vec3d radarPosM, Quatd radarToWorld, Vec3d targetPosM)
    {
        Vec3d worldDirection = Normalize(Subtract(targetPosM, radarPosM));
        Vec3d local = FrameRotation.Rotate(FrameRotation.Inverse(radarToWorld), worldDirection);
        double horizontal = Math.Sqrt((local.X * local.X) + (local.Y * local.Y));
        return (Math.Atan2(local.Y, local.X), Math.Atan2(local.Z, horizontal));
    }

    /// <summary>Speed-hold throttle: base cruise throttle plus proportional correction toward the anchor target speed.</summary>
    private static double HoldThrottle(Vec3d velocityMps, double desiredSpeedMps)
    {
        double speed = Math.Sqrt((velocityMps.X * velocityMps.X) + (velocityMps.Y * velocityMps.Y) + (velocityMps.Z * velocityMps.Z));
        return Math.Clamp(JetThrottleBase + (JetThrottleGain * (desiredSpeedMps - speed)), ThrottleMinimum, ThrottleMaximum);
    }

    /// <summary>
    /// Signed bank angle of a level-ish aircraft in radians: positive when the lift vector (body -Z) tilts
    /// toward the right wing (body +Y), i.e. a right bank. Returns the roll attitude that the FBW roll loop
    /// drives to <c>acos(1 / target_maneuver_g)</c>.
    /// </summary>
    private static double BankAngle(Quatd bodyToWorld)
    {
        Vec3d upWorld = FrameRotation.Rotate(bodyToWorld, new Vec3d(0.0, 0.0, -1.0));
        Vec3d rightWorld = FrameRotation.Rotate(bodyToWorld, new Vec3d(0.0, 1.0, 0.0));
        double rightHorizontalLength = Math.Sqrt((rightWorld.X * rightWorld.X) + (rightWorld.Y * rightWorld.Y));
        double upAlongRight = rightHorizontalLength > 1.0e-12
            ? ((upWorld.X * rightWorld.X) + (upWorld.Y * rightWorld.Y)) / rightHorizontalLength
            : 0.0;
        return Math.Atan2(upAlongRight, upWorld.Z);
    }

    // =========================================================================================================
    // firm_track_range
    // =========================================================================================================

    /// <summary>
    /// firm_track_range: for one range, run CRN trials of a fresh two-entity world; a trial succeeds as soon as
    /// any radar track reaches <see cref="TrackLifecycleState.Firm"/> within <c>max_scan_time_s</c>. Acquisition
    /// comes only from the radar's own search/steering (no track designation is injected; cue-only modes start
    /// from the initial line-of-sight cue). The bracket ends are measured with all trials; a mid-bracket probe
    /// may stop early once success/failure is mathematically decided. 12 bisection steps keep the low side
    /// meeting the required fraction.
    /// </summary>
    private (AnchorResult Result, int Evaluations) EvaluateFirmTrackRange(CandidateRadar radar, FitAnchor anchor, int anchorIndex)
    {
        ulong[] seeds = TrialSeedsFor(anchorIndex);
        SimDefSet assets = BuildSimAssets(radar, anchor);
        double required = anchor.RequiredFirmFraction!.Value;
        int maxTicks = (int)Math.Ceiling((anchor.MaxScanTimeS!.Value / SimDt) - TimeEpsilon);
        int trials = seeds.Length;
        int requiredSuccesses = (int)Math.Ceiling((required * trials) - 1e-9);
        double minRange = anchor.RangeMinM!.Value;
        double maxRange = anchor.RangeMaxM!.Value;

        SimStartStates minStart = CreateStartStates(anchor, minRange);
        SimStartStates maxStart = CreateStartStates(anchor, maxRange);
        double fractionMin = RunFirmTrackFraction(assets, anchor, in minStart, seeds, maxTicks);
        double fractionMax = RunFirmTrackFraction(assets, anchor, in maxStart, seeds, maxTicks);
        int evaluations = 2;
        if (fractionMin < required)
        {
            double shortfall = (required - fractionMin) / required;
            return (new AnchorResult
            {
                SimValue = minRange,
                AdditionalLoss = shortfall * shortfall,
                Note = "below bracket",
            }, evaluations);
        }

        if (fractionMax >= required)
        {
            double excess = fractionMax - required;
            return (new AnchorResult
            {
                SimValue = maxRange,
                AdditionalLoss = excess * excess,
                Note = "above bracket",
            }, evaluations);
        }

        double lo = minRange;
        double hi = maxRange;
        for (int step = 0; step < FirmBisectionSteps; step++)
        {
            double mid = 0.5 * (lo + hi);
            SimStartStates midStart = CreateStartStates(anchor, mid);
            bool meets = FirmTrackMeetsRequirement(assets, anchor, in midStart, seeds, requiredSuccesses, maxTicks);
            evaluations++;
            if (meets)
            {
                lo = mid;
            }
            else
            {
                hi = mid;
            }
        }

        return (new AnchorResult
        {
            SimValue = 0.5 * (lo + hi),
            AdditionalLoss = 0.0,
            Note = string.Empty,
        }, evaluations);
    }

    /// <summary>Full-trial firm-track fraction at one range (used for the bracket ends, where exact fractions feed the smoothing penalty).</summary>
    private static double RunFirmTrackFraction(SimDefSet assets, FitAnchor anchor, in SimStartStates start, ulong[] seeds, int maxTicks)
    {
        int successes = 0;
        for (int trial = 0; trial < seeds.Length; trial++)
        {
            if (RunFirmTrackTrial(assets, anchor, in start, seeds[trial], maxTicks))
            {
                successes++;
            }
        }

        return successes / (double)seeds.Length;
    }

    /// <summary>
    /// Mid-bracket probe with early stopping: once enough trials succeeded to meet the required count the
    /// answer is true, and once too many failed for the count to be reachable it is false. Trial order and
    /// seeds are unchanged, so the boolean is identical to running all trials.
    /// </summary>
    private static bool FirmTrackMeetsRequirement(SimDefSet assets, FitAnchor anchor, in SimStartStates start, ulong[] seeds, int requiredSuccesses, int maxTicks)
    {
        int trials = seeds.Length;
        int maxFailures = trials - requiredSuccesses;
        int successes = 0;
        int failures = 0;
        for (int trial = 0; trial < trials; trial++)
        {
            if (RunFirmTrackTrial(assets, anchor, in start, seeds[trial], maxTicks))
            {
                successes++;
                if (successes >= requiredSuccesses)
                {
                    return true;
                }
            }
            else
            {
                failures++;
                if (failures > maxFailures)
                {
                    return false;
                }
            }
        }

        return successes >= requiredSuccesses;
    }

    /// <summary>
    /// One firm-track trial. A fresh two-airframe world starts at the anchor geometry with the trial seed;
    /// both aircraft hold one-g level flight with zero bank (FBW pitch 0, roll 0, speed-hold throttle), the
    /// radar gets the plain initial command and is advanced one tick at a time. The trial succeeds on the
    /// first tick at which any active radar track is Firm.
    /// </summary>
    private static bool RunFirmTrackTrial(SimDefSet assets, FitAnchor anchor, in SimStartStates start, ulong seed, int maxTicks)
    {
        SimWorld world = SimWorld.CreateMultiBody(SimDt, seed, SimEntityCapacity, SimEventCapacity, assets.ConfigSetHash);
        var carrierInit = new FlightState(start.CarrierPos, start.CarrierVel, start.CarrierQuat, default);
        var targetInit = new FlightState(start.TargetPos, start.TargetVel, start.TargetQuat, default);
        EntityHandle carrier = world.SpawnAirframe(assets, CarrierPackKey, AirPackKey, null, in carrierInit, faction: 1);
        EntityHandle target = world.SpawnAirframe(assets, TargetPackKey, AirPackKey, null, in targetInit, faction: 2);
        RadarCommand command = CreateInitialCommand(anchor, in start);
        world.SetRadarCommand(carrier, in command);

        double desiredSpeed = anchor.TargetSpeedMps;
        Span<TrackSlot> tracks = stackalloc TrackSlot[SimWorld.MaxTracksPerSlot];
        for (int tick = 0; tick < maxTicks; tick++)
        {
            world.TryGetAirframeState(carrier, out FlightState carrierState, out _);
            world.TryGetAirframeState(target, out FlightState targetState, out _);
            var carrierInput = new PlayerInput { ThrottleLin = HoldThrottle(carrierState.VelocityMps, desiredSpeed) };
            var targetInput = new PlayerInput { ThrottleLin = HoldThrottle(targetState.VelocityMps, desiredSpeed) };
            world.SetAirframeInput(carrier, in carrierInput);
            world.SetAirframeInput(target, in targetInput);
            SimWorld.AdvanceSteps(ref world, default, 1, SimDt);
            if (HasFirmTrack(world, carrier, tracks))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>True when the radar has any active track in the Firm lifecycle state.</summary>
    private static bool HasFirmTrack(SimWorld world, EntityHandle carrier, Span<TrackSlot> tracks)
    {
        int count = world.GetActiveRadarTracks(carrier, tracks);
        for (int i = 0; i < count; i++)
        {
            if (tracks[i].State == TrackLifecycleState.Firm)
            {
                return true;
            }
        }

        return false;
    }

    // =========================================================================================================
    // track_rms_error
    // =========================================================================================================

    /// <summary>
    /// track_rms_error: for each CRN trial, fly the target for <c>duration_s</c> seconds while the radar tracks
    /// it. The target executes a sustained horizontal turn of load factor <c>target_maneuver_g</c>: for g &gt; 1
    /// it rolls to bank acos(1/g) and commands g through the FBW load-factor law, so the lift vector has a
    /// vertical component of about 1 g and a horizontal lateral component of sqrt(g^2 - 1) * g0 (about 4.9 g
    /// of lateral acceleration, 0.19 rad/s turn rate, for the canonical g = 5 at 250 m/s). g &lt;= 1 flies
    /// straight and level. The carrier flies straight along +X at the anchor target speed.
    ///
    /// The radar runs closed loop for every mode: before a firm track exists a cue-only mode (STT/SAM/ACM/RAM)
    /// is cued at the target's initial line of sight; afterwards the command designates the best active track
    /// (lowest TrackId Firm, else lowest TrackId Coasting) with the target as its hint, so the STT scheduler
    /// slews its own tracker estimate and the measurement error includes the tracking loop, not truth cueing.
    /// For raster modes the designation only enables expected-range-rate gating and target hints; the raster
    /// keeps its authored search behaviour.
    ///
    /// After every tick with elapsed time t &gt;= 1.5 s the truth target position is compared with
    /// TryGetRadarTrackEstimate(carrier, bestTrackId, t): the squared 3-D error is accumulated, and a sample
    /// with no Firm/Coasting track or an invalid estimate contributes anchor.RangeM^2 instead (so lost tracks
    /// are strongly penalised). Each trial's RMS is sqrt(mean squared error over its post-warm-up samples);
    /// the anchor value is the mean of the per-trial RMS values. The Note reports the total missing samples
    /// over all trials and samples when any sample was missing.
    /// </summary>
    private (AnchorResult Result, int Evaluations) EvaluateTrackRmsError(CandidateRadar radar, FitAnchor anchor, int anchorIndex)
    {
        ulong[] seeds = TrialSeedsFor(anchorIndex);
        SimDefSet assets = BuildSimAssets(radar, anchor);
        SimStartStates start = CreateStartStates(anchor, anchor.RangeM!.Value);
        int totalTicks = (int)Math.Ceiling((anchor.DurationS!.Value / SimDt) - TimeEpsilon);
        double sumRms = 0.0;
        long missingSamples = 0;
        long totalSamples = 0;
        for (int trial = 0; trial < seeds.Length; trial++)
        {
            (double rms, int trainingMissing, int trainingSamples) = RunTrackRmsTrial(assets, anchor, in start, seeds[trial], totalTicks);
            sumRms += rms;
            missingSamples += trainingMissing;
            totalSamples += trainingSamples;
        }

        double meanRms = sumRms / seeds.Length;
        string note = missingSamples > 0
            ? "no track for " + missingSamples.ToString(CultureInfo.InvariantCulture) + "/" + totalSamples.ToString(CultureInfo.InvariantCulture) + " samples"
            : string.Empty;
        return (new AnchorResult { SimValue = meanRms, AdditionalLoss = 0.0, Note = note }, seeds.Length);
    }

    /// <summary>
    /// One track_rms_error trial: fresh two-airframe world seeded with the trial seed, target maneuver and
    /// radar closed-loop designation as described on <see cref="EvaluateTrackRmsError"/>. Returns the trial's
    /// post-warm-up RMS error (metres), the number of samples scored as missing and the total sample count.
    /// </summary>
    private static (double Rms, int MissingSamples, int TotalSamples) RunTrackRmsTrial(SimDefSet assets, FitAnchor anchor, in SimStartStates start, ulong seed, int totalTicks)
    {
        double maneuverG = anchor.TargetManeuverG!.Value;
        double targetSpeed = anchor.TargetSpeedMps;
        double rangeM = anchor.RangeM!.Value;
        bool turning = maneuverG > 1.0;
        double desiredBankRad = turning ? Math.Acos(1.0 / maneuverG) : 0.0;
        double pitchCommand = turning
            ? Math.Clamp((maneuverG - 1.0) / (JetMaximumLoadFactor - 1.0), 0.0, 1.0)
            : 0.0;

        SimWorld world = SimWorld.CreateMultiBody(SimDt, seed, SimEntityCapacity, SimEventCapacity, assets.ConfigSetHash);
        var carrierInit = new FlightState(start.CarrierPos, start.CarrierVel, start.CarrierQuat, default);
        var targetInit = new FlightState(start.TargetPos, start.TargetVel, start.TargetQuat, default);
        EntityHandle carrier = world.SpawnAirframe(assets, CarrierPackKey, AirPackKey, null, in carrierInit, faction: 1);
        EntityHandle target = world.SpawnAirframe(assets, TargetPackKey, AirPackKey, null, in targetInit, faction: 2);

        RadarCommand openLoopCommand = CreateInitialCommand(anchor, in start);
        RadarCommand appliedCommand = openLoopCommand;
        world.SetRadarCommand(carrier, in appliedCommand);
        uint designatedTrackId = 0;

        double squaredErrorSum = 0.0;
        double missingPenalty = rangeM * rangeM;
        int missingSamples = 0;
        int sampleCount = 0;
        Span<TrackSlot> tracks = stackalloc TrackSlot[SimWorld.MaxTracksPerSlot];

        for (int tick = 1; tick <= totalTicks; tick++)
        {
            // Close the target's bank loop from truth attitude: roll toward acos(1/g) (positive bank = right
            // bank) and hold the commanded load factor with the FBW pitch channel. Both aircraft speed-hold.
            world.TryGetAirframeState(target, out FlightState targetState, out _);
            world.TryGetAirframeState(carrier, out FlightState carrierState, out _);
            double bankRad = BankAngle(targetState.BodyToWorld);
            double rollRateRadps = targetState.BodyRatesRadps.X;
            double rollCommand = Math.Clamp(
                (-BankProportionalGain * (bankRad - desiredBankRad)) - (BankRateDamping * rollRateRadps),
                -RollCommandLimit,
                RollCommandLimit);
            var targetInput = new PlayerInput
            {
                PitchLin = pitchCommand,
                RollLin = rollCommand,
                ThrottleLin = HoldThrottle(targetState.VelocityMps, targetSpeed),
            };
            var carrierInput = new PlayerInput
            {
                ThrottleLin = HoldThrottle(carrierState.VelocityMps, targetSpeed),
            };
            world.SetAirframeInput(target, in targetInput);
            world.SetAirframeInput(carrier, in carrierInput);

            SimWorld.AdvanceSteps(ref world, default, 1, SimDt);
            double t = world.Tick * SimDt;

            // Pick the current best active track: lowest TrackId Firm, otherwise lowest TrackId Coasting.
            int trackCount = world.GetActiveRadarTracks(carrier, tracks);
            uint bestFirmId = 0;
            uint bestCoastingId = 0;
            for (int i = 0; i < trackCount; i++)
            {
                ref readonly TrackSlot slot = ref tracks[i];
                if (slot.TrackId == 0)
                {
                    continue;
                }

                if (slot.State == TrackLifecycleState.Firm)
                {
                    if (bestFirmId == 0 || slot.TrackId < bestFirmId)
                    {
                        bestFirmId = slot.TrackId;
                    }
                }
                else if (slot.State == TrackLifecycleState.Coasting)
                {
                    if (bestCoastingId == 0 || slot.TrackId < bestCoastingId)
                    {
                        bestCoastingId = slot.TrackId;
                    }
                }
            }

            uint bestTrackId = bestFirmId != 0 ? bestFirmId : bestCoastingId;
            if (bestTrackId != designatedTrackId)
            {
                designatedTrackId = bestTrackId;
                appliedCommand = bestTrackId != 0
                    ? openLoopCommand with { DesignatedTrackId = bestTrackId, DesignatedTargetHint = target }
                    : openLoopCommand;
                world.SetRadarCommand(carrier, in appliedCommand);
            }

            // Warm-up samples (t < 1.5 s) are never scored.
            if (t + TimeEpsilon < TrackWarmupS)
            {
                continue;
            }

            sampleCount++;
            bool haveEstimate = false;
            if (bestTrackId != 0 && world.TryGetRadarTrackEstimate(carrier, bestTrackId, t, out OrdnanceTrackEstimate estimate) && estimate.Valid)
            {
                haveEstimate = true;
                if (world.TryGetAirframeState(target, out FlightState truth, out _))
                {
                    double dx = estimate.PositionM.X - truth.PositionM.X;
                    double dy = estimate.PositionM.Y - truth.PositionM.Y;
                    double dz = estimate.PositionM.Z - truth.PositionM.Z;
                    squaredErrorSum += (dx * dx) + (dy * dy) + (dz * dz);
                }
                else
                {
                    // The target disappeared from the world during the run: score the dropped sample.
                    haveEstimate = false;
                }
            }

            if (!haveEstimate)
            {
                missingSamples++;
                squaredErrorSum += missingPenalty;
            }
        }

        double rms = sampleCount > 0 ? Math.Sqrt(squaredErrorSum / sampleCount) : 0.0;
        return (rms, missingSamples, sampleCount);
    }

    // =========================================================================================================
    // Small pure helpers
    // =========================================================================================================

    /// <summary>
    /// Band resonance multiplier applied by <see cref="RfMath.QueryRcsM2"/> (SimCore's helper is internal):
    /// VHF/UHF 1.35, L/S 1.10, Ka/W 0.85, otherwise 1.0. Mirrored here to pre-divide the RCS so the effective
    /// value seen by the kernel equals the anchor RCS; if SimCore ever changes the table these constants must
    /// be updated with it.
    /// </summary>
    private static double BandResonanceMultiplier(RfBand band)
    {
        if ((band & (RfBand.Vhf | RfBand.Uhf)) != 0)
        {
            return 1.35;
        }

        if ((band & (RfBand.L | RfBand.S)) != 0)
        {
            return 1.10;
        }

        if ((band & (RfBand.Ka | RfBand.W)) != 0)
        {
            return 0.85;
        }

        return 1.0;
    }

    private static bool IsFinite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);

    private static Vec3d Subtract(Vec3d a, Vec3d b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);

    private static Vec3d Normalize(Vec3d v)
    {
        double length = Math.Sqrt((v.X * v.X) + (v.Y * v.Y) + (v.Z * v.Z));
        return length > 0.0 ? new Vec3d(v.X / length, v.Y / length, v.Z / length) : new Vec3d(1.0, 0.0, 0.0);
    }
}
