using System.Globalization;
using System.Reflection;
using SimCore;
using SimCore.Contracts;

namespace IirViewer;

public enum StartAspect
{
    Rear,
    Front,
    Side,
}

public enum FlareMode
{
    None,
    CoupleBursts,
    ConstantInterval,
}

public enum PlaneBehavior
{
    Straight,
    TurnAway,
    TurnToward,
    ConstantRollPitchDefense,
}

/// <summary>Composable viewer-owned engagement choices. All motion still comes from SimWorld.</summary>
public readonly record struct ScenarioOptions(
    StartAspect Aspect,
    bool Afterburner,
    FlareMode Flares,
    PlaneBehavior Behavior,
    bool DircmPod = false);

/// <summary>
/// Viewer harness around the real multi-body SimWorld. The viewer owns only the synthetic
/// engagement setup, target control inputs, display cadence, cue timing and rendering. Frames,
/// Gen4 tracking, IR coast/reacquisition, DigitalHybridGnc guidance, missile flight, target
/// flight dynamics and the proximity fuze are all produced by unmodified SimCore systems inside
/// SimWorld.AdvanceSteps.
/// </summary>
public sealed class IirDemoSim
{
    public const double Dt = 1.0 / 120.0;
    public const int TicksPerDisplayFrame = 2; // Aligns display cadence with R-74M2's 60 Hz FPA.
    public const double MaxDurationS = 12.0;

    private const int EntityCapacity = 24;
    private const int EventCapacity = 256;
    private const ulong EngagementSeed = 1234UL;
    private const double LaunchRangeM = 6000.0;
    private const double SideLaunchRangeM = 4000.0;
    // Dual-regime F-16A mil_throttle is 0.8: 0.8 commands dry MIL (AbPowerFrac == 0), 1.0 commands full AB.
    private const double TargetMilThrottle = 0.8;
    private const double TargetAbThrottle = 1.0;
    private const double AltitudeM = 5000.0;
    // Local speed of sound in the 5 km standard atmosphere is ~320.55 m/s.
    private const double EncounterSpeedOfSoundMps = 320.55;
    private const double TargetSpeedMps = 1.5 * EncounterSpeedOfSoundMps;
    private const double MissileLaunchSpeedMps = 2.5 * EncounterSpeedOfSoundMps;
    private const double ProximityRadiusM = 12.0;
    private const int HoldAfterFuzeFrames = 45;

    // Viewer-owned trigger/timing choices for the real SimWorld.DispenseFlare call.
    private const double CoupleStartRangeM = 600.0;
    private const double SideFlareStartAfterLockS = 0.8;
    private const double CoupleBurstSpacingS = 0.45;
    private const double ConstantIntervalS = 0.5;
    private const int CoupleFlaresPerBurst = 4;
    private const double CoupleEjectionMps = 24.0;
    private const double CoupleReleaseSpanS = 0.06;
    private const int MaxIntervalFlares = 20;
    private const double IntervalEjectionMps = 30.0;
    private const double InverseSqrtTwo = 0.7071067811865476;

    // Viewer-owned pilot commands for the F-16A's FBW control law.
    // ControlLaws.cs maps PitchLin >= 0 to [1 g, +max g] (pull-up) and PitchLin < 0 to [min g, 1 g) (push-down).
    private const double TurnAwayMaxBankRad = 1.05;
    private const double TurnAwayBankGain = 2.0;
    private const double TurnAwayRollRateDamping = 0.25;
    private const double TurnManeuverPitchInput = 1.0; // Full +9 g pull for crisp turns
    private const double StraightRollGain = 0.8;
    private const double StraightRollRateDamping = 0.15;
    private const double DefenseRollInput = 1.0;   // Max roll input for vigorous FBW roll
    private const double DefensePitchInput = 1.0;  // Max positive-g pitch-UP pull input
    private const double StandardGravityMps2 = 9.80665;
    // Truth evaluation and R-74M2 failure-mode thresholds (anchored to configs/ordnance/r74m2.yaml).
    private const double TruthTrackConeDeg = 1.5;
    private const double TruthFlareSeductionMinFraction = 0.25;
    private const double TruthTerminalFlareMinFraction = 0.35;
    private const double TruthOnTargetMinFraction = 0.50;
    private const double LowEnergySpeedMps = EncounterSpeedOfSoundMps; // Mach 1.0 at 5 km ISA
    private const double MissileGLimitNearG = 24.0;                     // Near R-74M2 high-speed lateral limit
    private const double MissileGLimitCpaG = 20.0;                      // High sustained lateral G right at CPA
    // R-74M2 aero reference constants at 5 km ISA for dynamic-pressure-aware available-G classification.
    private const double MissileDryMassKg = 89.0;
    private const double MissileRefAreaM2 = 0.0227;
    private const double MissileCnMax = 10.0;
    private const double MissileStructuralMaxG = 60.0;
    private const double EncounterAirDensityKgM3 = 0.7364;
    private const double GravityMps2 = 9.80665;
    private const double FinMaxNearRad = 0.33;                          // r74m2 fin_max_rad = 0.35 rad
    private const double HighLosRateDegS = 55.0;                        // Near r74m2 max_slew_rate_radps = 60 deg/s
    private const int SustainedLimitTicks = 5;                          // >= 42 ms sustained saturation/limit
    private const double TerminalWindowS = 1.0;
    private const double DegreesPerRadian = 180.0 / Math.PI;

    private static readonly FieldInfo WorldRasterizerField =
        typeof(SimWorld).GetField("iirRasterizer", BindingFlags.Instance | BindingFlags.NonPublic)
        ?? throw new InvalidOperationException("SimWorld.iirRasterizer was not found.");
    private static readonly FieldInfo ThermalScratchField =
        typeof(SimWorld).GetField("eoIrThermalScratch", BindingFlags.Instance | BindingFlags.NonPublic)
        ?? throw new InvalidOperationException("SimWorld.eoIrThermalScratch was not found.");
    private static readonly FieldInfo PrimitiveScratchField =
        typeof(SimWorld).GetField("eoIrPrimitiveScratch", BindingFlags.Instance | BindingFlags.NonPublic)
        ?? throw new InvalidOperationException("SimWorld.eoIrPrimitiveScratch was not found.");

    private readonly record struct Preset(string Key, string Label, ScenarioOptions Options);

    private static readonly Preset[] Presets =
    [
        new("ab_intercept", "Afterburning Intercept (Guided)", new(StartAspect.Rear, true, FlareMode.None, PlaneBehavior.Straight)),
        new("ab_flare_salvo", "Afterburning Target + Flare Bursts", new(StartAspect.Rear, true, FlareMode.CoupleBursts, PlaneBehavior.Straight)),
        new("mil_flare_coast", "Dry Target + Flare Bursts + Roll/Pitch Defense (NCC Coast)", new(StartAspect.Rear, false, FlareMode.CoupleBursts, PlaneBehavior.ConstantRollPitchDefense)),
        new("dircm_glare", "DIRCM Full-Power Halo (Saturation Coast)", new(StartAspect.Rear, true, FlareMode.None, PlaneBehavior.Straight, true)),
    ];

    private SimWorld _world = null!;
    private SimDefSet _assets = null!;
    private CpuIirRasterizer _rasterizer = null!;

    private ScenarioOptions _options = Presets[0].Options;
    private string _scenario = Presets[0].Key;
    private IirCapabilityFlags _caps = IirCapabilityPresets.ModernWvrIir;
    private EntityHandle _target;
    private EntityHandle _missile;
    private EntityHandle _pod;

    private readonly float[] _frame = new float[CpuIirRasterizer.PixelCount];
    private readonly List<EntityHandle> _flareHandles = new(24);
    private readonly List<(double X, double Y, double Z, double Burn)> _flareDots = new(24);
    private readonly CausalEvent[] _eventScratch = new CausalEvent[64];

    private bool _finished;
    private bool _exploded;
    private bool _batteryExpired;
    private bool _targetDestroyed;
    private bool _dircmStarted;
    private bool _dircmReleased;
    private int _dircmCoastFrames;
    private int _displayFrameIdx;
    private int _postExplosionFrames;
    private bool _haveSeeker;
    private bool _haveGuidance;
    private bool _haveHybrid;
    private bool _haveNav;
    private bool _haveDircmBeam;
    private bool _everCoastSat;
    private bool _everCoastNcc;
    private bool _activeCoastSat;
    private bool _activeCoastNcc;
    private bool _everResolved;
    private bool _everLocked;
    private int _everMaxCoastTriggers;
    private double _firstLockTimeS = -1.0;
    private double _flareTriggerTimeS = -1.0;
    private double _nextBurstTimeS;
    private int _burstsReleased;
    private int _intervalBurstIndex;
    private double _rangeM;
    private double _minRangeM = double.PositiveInfinity;
    private double _cpaTimeS;
    private readonly List<TruthFrameSample> _truthFrames = new(384);
    private double _minVal;
    private double _maxVal;
    private double _terminalMissileSpeedMps;
    private double _peakTargetRollRateRadps;
    private double _firstFlareReleaseS = -1.0;
    private double _peakMissileGLoad;
    private double _peakPlaneGLoad;
    private double _peakMissileLateralGLoad;
    private double _peakPlaneNormalGLoad;
    private Vec3d _previousMissileVelocityMps;
    private Vec3d _previousTargetVelocityMps;
    private Quatd _previousMissileAttitude;
    private Quatd _previousTargetAttitude;
    private Vec3d _previousGimbalDirBody;
    private bool _havePreviousGimbal;
    private double _runningPeakGimbalOffBoresightDeg;
    private double _runningPeakGimbalSlewDegS;
    private double _runningPeakLosRateDegS;
    private double _runningPeakCmdRateRadps;
    private bool _runningEverFinSaturated;
    private int _consecGimbalLimitTicks;
    private int _consecSlewSatTicks;
    private bool _runningSustainedGimbalLimit;
    private bool _runningSustainedSlewSat;
    private bool _runningEverSatBreak;
    private double _lastSatEventTimeS = -1.0;
    private double _cpaPeakGimbalOffBoresightDeg;
    private double _cpaPeakGimbalSlewDegS;
    private double _cpaPeakLosRateDegS;
    private double _cpaPeakCmdRateRadps;
    private double _cpaPeakMissileLateralGLoad;
    private double _cpaMissileSpeedMps;
    private double _cpaMissileLateralGLoad;
    private bool _cpaEverFinSaturated;
    private bool _cpaSustainedGimbalLimit;
    private bool _cpaSustainedSlewSat;
    private bool _cpaEverSatBreak;
    private double _cpaLastSatEventTimeS = -1.0;
    private bool _cpaActiveCoastSat;
    private double _currentMissileLateralGLoad;
    private bool _havePreviousMissileState;
    private bool _havePreviousTargetState;
    private Vec3d _explosionPos;
    private ReasonCode _fuzeReason;

    private IrSeekerState _lastSeeker;
    private IrSeekerDiagnostics _lastDiag;
    private OrdnanceState _lastMissile;
    private OrdnanceGuidanceState _lastGuidance;
    private FlightState _lastTarget;
    private PlayerInput _lastInput;
    private SubsystemKills _targetKills;
    private HybridGncEstimate _lastHybrid;
    private OrdnanceNavState _lastNav;
    private DircmBeam _lastBeam;

    public bool Playing { get; set; } = true;
    public string Scenario => _scenario;
    public ScenarioOptions Options => _options;
    public IirCapabilityFlags Capabilities => _caps;

    public readonly record struct HeadlessResult(
        bool Exploded,
        bool PlaneHit,
        string Kills,
        double CpaM,
        double MinRangeM,
        double SimTimeS,
        bool EverCoastSat,
        bool EverCoastNcc,
        int FlaresDispensed,
        bool EverLocked,
        bool EverResolved,
        int MaxCoastTriggers,
        double FinalMissileSpeedMps,
        double PeakTargetRollRateRadps,
        double FirstFlareReleaseS,
        double PeakMissileGLoad,
        double PeakPlaneGLoad,
        double PeakMissileLateralGLoad,
        double PeakPlaneNormalGLoad,
        string Outcome,
        double CpaTimeS,
        int RenderedFrames,
        int TargetTrackFrames,
        int FlareLockFrames,
        int UntrackedFrames,
        int MissMemoryFrames,
        double TargetTrackFraction,
        double FlareLockFraction,
        bool BatteryExpired = false,
        string FailureDetail = "",
        double CpaMissileSpeedMps = 0.0,
        double CpaMissileLateralGLoad = 0.0,
        double PeakGimbalOffBoresightDeg = 0.0,
        double PeakGimbalSlewDegS = 0.0,
        double PeakLosRateDegS = 0.0,
        double PeakCmdRateRadps = 0.0,
        bool EverFinSaturated = false,
        double TerminalTargetTrackFraction = 0.0);

    private enum TruthTrackClass
    {
        Untracked,
        Target,
        Flare,
    }

    private readonly record struct TruthFrameSample(double TimeS, TruthTrackClass Class, bool MissMemory);

    public static IReadOnlyList<(string Key, string Label)> AvailableScenarios =>
        Presets.Select(p => (p.Key, p.Label)).ToArray();

    public IirDemoSim()
    {
        Reset();
    }

    private static Preset ResolvePreset(string scenario)
    {
        foreach (Preset preset in Presets)
        {
            if (preset.Key == scenario)
            {
                return preset;
            }
        }

        return Presets[0];
    }

    public static bool TryParseAspect(string? value, out StartAspect aspect)
    {
        switch (value?.Trim().ToLowerInvariant())
        {
            case "rear":
                aspect = StartAspect.Rear;
                return true;
            case "front":
                aspect = StartAspect.Front;
                return true;
            case "side":
                aspect = StartAspect.Side;
                return true;
            default:
                aspect = default;
                return false;
        }
    }

    public static bool TryParseFlares(string? value, out FlareMode mode)
    {
        switch (value?.Trim().ToLowerInvariant())
        {
            case "none":
                mode = FlareMode.None;
                return true;
            case "bursts":
            case "couple":
            case "couple_bursts":
                mode = FlareMode.CoupleBursts;
                return true;
            case "interval":
            case "constant":
            case "constant_interval":
                mode = FlareMode.ConstantInterval;
                return true;
            default:
                mode = default;
                return false;
        }
    }

    public static bool TryParseBehavior(string? value, out PlaneBehavior behavior)
    {
        switch (value?.Trim().ToLowerInvariant())
        {
            case "straight":
                behavior = PlaneBehavior.Straight;
                return true;
            case "turn_away":
            case "turn":
                behavior = PlaneBehavior.TurnAway;
                return true;
            case "turn_toward":
            case "toward":
            case "turn_into":
            case "turn_into_missile":
                behavior = PlaneBehavior.TurnToward;
                return true;
            case "roll_pitch":
            case "defense":
            case "constant_roll_pitch_defense":
                behavior = PlaneBehavior.ConstantRollPitchDefense;
                return true;
            default:
                behavior = default;
                return false;
        }
    }

    public static string AspectKey(StartAspect aspect) => aspect switch
    {
        StartAspect.Rear => "rear",
        StartAspect.Front => "front",
        StartAspect.Side => "side",
        _ => "rear",
    };

    public static string FlareKey(FlareMode mode) => mode switch
    {
        FlareMode.None => "none",
        FlareMode.CoupleBursts => "bursts",
        FlareMode.ConstantInterval => "interval",
        _ => "none",
    };

    public static string BehaviorKey(PlaneBehavior behavior) => behavior switch
    {
        PlaneBehavior.Straight => "straight",
        PlaneBehavior.TurnAway => "turn_away",
        PlaneBehavior.TurnToward => "turn_toward",
        PlaneBehavior.ConstantRollPitchDefense => "roll_pitch",
        _ => "straight",
    };

    public static string DescribeOptions(ScenarioOptions options) =>
        $"{AspectKey(options.Aspect)} aspect · AB {(options.Afterburner ? "on" : "off")} · flares {FlareKey(options.Flares)} · {BehaviorKey(options.Behavior)}" +
        (options.DircmPod ? " · DIRCM pod" : string.Empty);

    public void SetScenario(string scenario)
    {
        Preset preset = ResolvePreset(scenario);
        _scenario = preset.Key;
        _options = preset.Options;
        Reset();
    }

    public void SetOptions(ScenarioOptions options)
    {
        _options = options;
        _scenario = "custom";
        Reset();
    }

    public void SetCapabilities(IirCapabilityFlags caps)
    {
        _caps = caps & IirCapabilityFlags.DefinedMask;
        Reset();
    }

    private double ActiveTargetThrottle => _options.Afterburner ? TargetAbThrottle : TargetMilThrottle;

    public void Reset()
    {
        _assets = ViewerAssets.Load(_caps);
        _world = SimWorld.CreateMultiBody(Dt, EngagementSeed, EntityCapacity, EventCapacity, _assets.ConfigSetHash);
        _rasterizer = (CpuIirRasterizer?)WorldRasterizerField.GetValue(_world)
            ?? throw new InvalidOperationException("The SimWorld rasterizer was not initialized.");

        (Vec3d targetPosition, Vec3d targetVelocity) = InitialTarget(_options.Aspect);
        var targetState = new FlightState(
            targetPosition,
            targetVelocity,
            HeadingQuaternion(targetVelocity.X, targetVelocity.Y),
            default);
        _target = _world.SpawnAirframe(
            _assets,
            ViewerAssets.AirframeAssetKey,
            ViewerAssets.AtmosphereAssetKey,
            null,
            in targetState);
        _lastInput = new PlayerInput { ThrottleLin = ActiveTargetThrottle };
        _world.SetAirframeInput(_target, in _lastInput);

        if (_options.DircmPod)
        {
            var podState = new OrdnanceState(
                new Vec3d(1200.0, 30.0, AltitudeM),
                new Vec3d(0.0, 0.0, 0.0),
                new Quatd(0.0, 0.0, 0.0, 1.0),
                default,
                0.0);
            _pod = _world.SpawnOrdnance(_assets, ViewerAssets.PodAssetKey, ViewerAssets.AtmosphereAssetKey, in podState);
        }
        else
        {
            _pod = default;
        }

        var missileState = new OrdnanceState(
            new Vec3d(0.0, 0.0, AltitudeM),
            new Vec3d(MissileLaunchSpeedMps, 0.0, 0.0),
            new Quatd(0.0, 0.0, 0.0, 1.0),
            default,
            0.0);
        var warhead = new WarheadParameters(0.2, ProximityRadiusM, 0.7, 5.0, 100.0, 2.0);
        _missile = _world.SpawnOrdnance(
            _assets,
            ViewerAssets.MissileAssetKey,
            ViewerAssets.AtmosphereAssetKey,
            in missileState,
            warhead: in warhead,
            hasWarhead: true,
            faction: 1);

        _flareHandles.Clear();
        _flareDots.Clear();
        _finished = false;
        _exploded = false;
        _batteryExpired = false;
        _targetDestroyed = false;
        _dircmStarted = false;
        _dircmReleased = false;
        _dircmCoastFrames = 0;
        _displayFrameIdx = 0;
        _postExplosionFrames = 0;
        _haveSeeker = false;
        _haveGuidance = false;
        _haveHybrid = false;
        _haveNav = false;
        _haveDircmBeam = false;
        _everCoastSat = false;
        _everCoastNcc = false;
        _activeCoastSat = false;
        _activeCoastNcc = false;
        _everResolved = false;
        _everLocked = false;
        _everMaxCoastTriggers = 0;
        _firstLockTimeS = -1.0;
        _flareTriggerTimeS = -1.0;
        _nextBurstTimeS = 0.0;
        _burstsReleased = 0;
        _intervalBurstIndex = 0;
        _rangeM = _options.Aspect == StartAspect.Side ? SideLaunchRangeM : LaunchRangeM;
        _minRangeM = double.PositiveInfinity;
        _cpaTimeS = 0.0;
        _truthFrames.Clear();
        _minVal = 0.0;
        _maxVal = 0.0;
        _terminalMissileSpeedMps = 0.0;
        _peakTargetRollRateRadps = 0.0;
        _firstFlareReleaseS = -1.0;
        _peakMissileGLoad = 0.0;
        _peakPlaneGLoad = 0.0;
        _peakMissileLateralGLoad = 0.0;
        _peakPlaneNormalGLoad = 0.0;
        _havePreviousMissileState = false;
        _havePreviousTargetState = false;
        _previousMissileVelocityMps = default;
        _previousTargetVelocityMps = default;
        _previousMissileAttitude = default;
        _previousTargetAttitude = default;
        _previousGimbalDirBody = default;
        _havePreviousGimbal = false;
        _runningPeakGimbalOffBoresightDeg = 0.0;
        _runningPeakGimbalSlewDegS = 0.0;
        _runningPeakLosRateDegS = 0.0;
        _runningPeakCmdRateRadps = 0.0;
        _runningEverFinSaturated = false;
        _consecGimbalLimitTicks = 0;
        _consecSlewSatTicks = 0;
        _runningSustainedGimbalLimit = false;
        _runningSustainedSlewSat = false;
        _runningEverSatBreak = false;
        _lastSatEventTimeS = -1.0;
        _cpaPeakGimbalOffBoresightDeg = 0.0;
        _cpaPeakGimbalSlewDegS = 0.0;
        _cpaPeakLosRateDegS = 0.0;
        _cpaPeakCmdRateRadps = 0.0;
        _cpaPeakMissileLateralGLoad = 0.0;
        _cpaMissileSpeedMps = 0.0;
        _cpaMissileLateralGLoad = 0.0;
        _cpaEverFinSaturated = false;
        _cpaSustainedGimbalLimit = false;
        _cpaSustainedSlewSat = false;
        _cpaEverSatBreak = false;
        _cpaLastSatEventTimeS = -1.0;
        _cpaActiveCoastSat = false;
        _currentMissileLateralGLoad = 0.0;
        _explosionPos = default;
        _fuzeReason = ReasonCode.None;
        _lastSeeker = default;
        _lastDiag = default;
        _lastMissile = default;
        _lastGuidance = default;
        _lastTarget = default;
        _targetKills = SubsystemKills.None;
        _lastHybrid = default;
        _lastNav = default;
        _lastBeam = default;
        Array.Clear(_frame);

        // Seed finite-difference loads with the actual spawned states so the first tick counts.
        if (_world.TryGetOrdnanceState(_missile, out OrdnanceState initialMissile, out _))
        {
            _previousMissileVelocityMps = initialMissile.VelocityMps;
            _previousMissileAttitude = initialMissile.BodyToWorld;
            _cpaMissileSpeedMps = Norm(initialMissile.VelocityMps);
            _havePreviousMissileState = true;
        }
        if (_world.TryGetAirframeState(_target, out FlightState initialTarget, out _))
        {
            _previousTargetVelocityMps = initialTarget.VelocityMps;
            _previousTargetAttitude = initialTarget.BodyToWorld;
            _havePreviousTargetState = true;
            if (_havePreviousMissileState)
            {
                _minRangeM = Distance(initialMissile.PositionM, initialTarget.PositionM);
                _rangeM = _minRangeM;
            }
        }

        // Match the old viewer's reset behavior: a reset lands on a fresh, populated frame.
        AdvanceDisplayFrame(autoReset: false);
    }

    private static (Vec3d Position, Vec3d Velocity) InitialTarget(StartAspect aspect) => aspect switch
    {
        StartAspect.Rear => (new Vec3d(LaunchRangeM, 0.0, AltitudeM), new Vec3d(TargetSpeedMps, 0.0, 0.0)),
        StartAspect.Front => (new Vec3d(LaunchRangeM, 0.0, AltitudeM), new Vec3d(-TargetSpeedMps, 0.0, 0.0)),
        // Side starts at 4 km and crosses at the same Mach 1.5 target speed as rear/front.
        StartAspect.Side => (new Vec3d(SideLaunchRangeM, 0.0, AltitudeM), new Vec3d(0.0, TargetSpeedMps, 0.0)),
        _ => (new Vec3d(LaunchRangeM, 0.0, AltitudeM), new Vec3d(TargetSpeedMps, 0.0, 0.0)),
    };

    // SimWorld stores FRD-to-ENU attitude. Convert ENU heading (atan2(y, x): 0=+X East, +pi/2=+Y North)
    // to NED yaw (pi/2 - enuYaw) so body +Z (down/belly) points ENU -Z (down), not inverted.
    private static Quatd HeadingQuaternion(double forwardX, double forwardY)
    {
        double nedYaw = (Math.PI * 0.5) - Math.Atan2(forwardY, forwardX);
        return FrameRotation.BodyToWorld(nedYaw, 0.0, 0.0);
    }

    public void StepFrame()
    {
        if (_finished)
        {
            _postExplosionFrames++;
            if (_postExplosionFrames > HoldAfterFuzeFrames)
            {
                Reset();
            }

            return;
        }

        AdvanceDisplayFrame(autoReset: true);
    }

    private void AdvanceDisplayFrame(bool autoReset)
    {
        for (int i = 0; i < TicksPerDisplayFrame && !_finished; i++)
        {
            AdvanceTick();
        }

        _displayFrameIdx++;
        if (autoReset && !_finished && _world.Tick * Dt >= MaxDurationS)
        {
            Reset();
        }
    }

    private void AdvanceTick()
    {
        ApplyTargetControls();
        UpdateFlareSchedule();

        if (_options.DircmPod && _dircmStarted && !_dircmReleased)
        {
            AimDircmAtMissile();
        }

        SimWorld.AdvanceSteps(ref _world, default, 1, Dt);
        DrainEvents();
        ObserveAfterTick();
    }

    private void ApplyTargetControls()
    {
        var input = new PlayerInput { ThrottleLin = ActiveTargetThrottle };
        FlightState target = default;
        OrdnanceState missile = default;
        bool haveTarget = _world.Entities.IsAlive(_target) &&
            _world.TryGetAirframeState(_target, out target, out _);
        bool haveMissile = _world.Entities.IsAlive(_missile) &&
            _world.TryGetOrdnanceState(_missile, out missile, out _);
        if (!haveTarget)
        {
            return;
        }

        if (_options.Behavior == PlaneBehavior.Straight)
        {
            // F-16A FBW commands +1 g level flight at PitchLin = 0. Keep wings level upright with roll damping.
            // True FRD-to-ENU roll angle phi (+ = right wing down, same sign as +p / +RollLin).
            Vec3d wing = FrameRotation.Rotate(target.BodyToWorld, new Vec3d(0.0, 1.0, 0.0));
            Vec3d down = FrameRotation.Rotate(target.BodyToWorld, new Vec3d(0.0, 0.0, 1.0));
            double phiRad = Math.Atan2(-wing.Z, -down.Z);
            input = input with
            {
                RollLin = Math.Clamp((-phiRad * StraightRollGain) - (target.BodyRatesRadps.X * StraightRollRateDamping), -1.0, 1.0),
                PitchLin = 0.0,
            };
        }
        else if ((_options.Behavior == PlaneBehavior.TurnAway || _options.Behavior == PlaneBehavior.TurnToward) && haveMissile)
        {
            // Bank toward the side that rotates the nose away from (TurnAway) or into
            // (TurnToward) the live missile bearing, then command positive g pull under FBW.
            Vec3d bearing = _options.Behavior == PlaneBehavior.TurnAway
                ? Relative(target.PositionM, missile.PositionM)
                : Relative(missile.PositionM, target.PositionM);
            double desiredHeading = Math.Atan2(bearing.Y, bearing.X);
            Vec3d forward = FrameRotation.Rotate(target.BodyToWorld, new Vec3d(1.0, 0.0, 0.0));
            double currentHeading = Math.Atan2(forward.Y, forward.X);
            double error = Math.Atan2(Math.Sin(desiredHeading - currentHeading), Math.Cos(desiredHeading - currentHeading));
            if (error < -Math.PI + 0.25)
            {
                // Deterministic turn direction for a target pointing almost exactly at us.
                error = Math.PI;
            }

            // True FRD-to-ENU roll angle phi (+ = right wing down, matches +p / +RollLin;
            // positive ENU heading error requires left bank phi < 0).
            Vec3d wing = FrameRotation.Rotate(target.BodyToWorld, new Vec3d(0.0, 1.0, 0.0));
            Vec3d down = FrameRotation.Rotate(target.BodyToWorld, new Vec3d(0.0, 0.0, 1.0));
            double phiRad = Math.Atan2(-wing.Z, -down.Z);
            double desiredPhiRad = -Math.Clamp(error * 3.0, -1.0, 1.0) * TurnAwayMaxBankRad;
            double bankReady = Math.Clamp(Math.Abs(phiRad) / 0.55, 0.0, 1.0);
            double urgency = Math.Clamp(Math.Abs(error) / 0.25, 0.0, 1.0);
            double maneuver = urgency * bankReady;
            input = input with
            {
                RollLin = Math.Clamp(((desiredPhiRad - phiRad) * TurnAwayBankGain) - (target.BodyRatesRadps.X * TurnAwayRollRateDamping), -1.0, 1.0),
                PitchLin = Math.Clamp(TurnManeuverPitchInput * maneuver, -1.0, 1.0),
            };
        }
        else if (_options.Behavior == PlaneBehavior.ConstantRollPitchDefense)
        {
            input = input with
            {
                RollLin = DefenseRollInput,
                PitchLin = DefensePitchInput,
            };
        }

        _lastInput = input;
        _world.SetAirframeInput(_target, in input);
    }

    private void UpdateFlareSchedule()
    {
        if (_options.Flares == FlareMode.None ||
            !_world.Entities.IsAlive(_target) ||
            !_world.TryGetOrdnanceState(_missile, out OrdnanceState missile, out _) ||
            !_world.TryGetAirframeState(_target, out FlightState target, out _))
        {
            return;
        }

        double nowS = _world.Tick * Dt;
        double range = Distance(missile.PositionM, target.PositionM);
        if (_flareTriggerTimeS < 0.0)
        {
            // Constant interval starts at tick 0 for every aspect, lock state and range.
            // Couple bursts remains a close-range reaction: 600 m rear/front, or after the
            // first real lock on a crossing side-aspect target.
            bool start = _options.Flares == FlareMode.ConstantInterval ||
                (_options.Aspect == StartAspect.Side
                    ? _firstLockTimeS >= 0.0 && nowS - _firstLockTimeS >= SideFlareStartAfterLockS
                    : range <= CoupleStartRangeM);
            if (!start)
            {
                return;
            }

            _flareTriggerTimeS = nowS;
            _nextBurstTimeS = nowS;
        }

        if (_options.Flares == FlareMode.CoupleBursts)
        {
            if (_burstsReleased >= 2 || nowS + 1e-9 < _nextBurstTimeS)
            {
                return;
            }

            int sign = _burstsReleased == 0 ? 1 : -1;
            ReleaseFlares(CoupleFlaresPerBurst, VeeEjection(sign, CoupleEjectionMps), CoupleReleaseSpanS);
            _burstsReleased++;
            _nextBurstTimeS = nowS + CoupleBurstSpacingS;
            return;
        }

        if (_options.Flares == FlareMode.ConstantInterval &&
            nowS + 1e-9 >= _nextBurstTimeS &&
            _flareHandles.Count < MaxIntervalFlares)
        {
            int sign = (_intervalBurstIndex & 1) == 0 ? 1 : -1;
            ReleaseFlares(1, VeeEjection(sign, IntervalEjectionMps), 0.0);
            _intervalBurstIndex++;
            _nextBurstTimeS = nowS + ConstantIntervalS;
        }
    }

    // Symmetric downward-opening V (∧): each sign is one downward/outward arm. Body X is
    // exactly zero, so this is only the ejection impulse; DispenseFlare still adds the
    // aircraft's inherited flight velocity, as it physically does for any dispensed store.
    private static Vec3d VeeEjection(int sign, double magnitudeMps) => new(
        0.0,
        sign * magnitudeMps * InverseSqrtTwo,
        -magnitudeMps * InverseSqrtTwo);

    private void ReleaseFlares(int count, Vec3d ejectionVelocityBodyMps, double releaseSpanS)
    {
        if (_firstFlareReleaseS < 0.0)
        {
            _firstFlareReleaseS = _world.Tick * Dt;
        }

        _world.DispenseFlare(
            _assets,
            ViewerAssets.FlareAssetKey,
            ViewerAssets.AtmosphereAssetKey,
            _target,
            out _,
            flareCount: count,
            releaseSpanS: releaseSpanS,
            ejectionVelocityBodyMps: ejectionVelocityBodyMps);
    }

    private void AimDircmAtMissile()
    {
        if (!_world.TryGetOrdnanceState(_pod, out OrdnanceState podState, out _) ||
            !_world.TryGetOrdnanceState(_missile, out OrdnanceState missileState, out _))
        {
            return;
        }

        Vec3d toMissile = Relative(missileState.PositionM, podState.PositionM);
        double range = Norm(toMissile);
        if (!(range > 1.0))
        {
            return;
        }

        var cue = new DircmCue
        {
            Valid = true,
            DirectionWorld = new Vec3d(toMissile.X / range, toMissile.Y / range, toMissile.Z / range),
            RangeM = range,
            VictimPassband = SpectralBandMask.MwirCont,
            DomeCosineAlpha = 1.0,
            CueToken = 21u,
        };
        _world.SetDircmCue(_pod, in cue);
    }

    private void DrainEvents()
    {
        int count = _world.Events.Drain(_eventScratch);
        for (int i = 0; i < count; i++)
        {
            CausalEvent evt = _eventScratch[i];
            if (evt.Code == EventCode.FlareDeployed && evt.Subject == _target)
            {
                _flareHandles.Add(evt.Target);
            }
            else if (evt.Code == EventCode.BatteryExpired && evt.Subject == _missile)
            {
                _batteryExpired = true;
            }
            else if (evt.Code == EventCode.FuzeTriggered && evt.Target == _target && evt.Subject == _missile)
            {
                _exploded = true;
                _finished = true;
                _fuzeReason = evt.Reason;
                if (_world.Entities.IsAlive(_missile) &&
                    _world.TryGetOrdnanceState(_missile, out OrdnanceState ms, out _))
                {
                    _explosionPos = ms.PositionM;
                    _terminalMissileSpeedMps = Norm(ms.VelocityMps);
                }
                else
                {
                    _explosionPos = _lastMissile.PositionM;
                    _terminalMissileSpeedMps = Norm(_lastMissile.VelocityMps);
                }
            }
        }
    }

    private void ObserveAfterTick()
    {
        if (_world.TryGetIrSeekerState(_missile, out IrSeekerState seeker, out IrSeekerDiagnostics diag))
        {
            _lastSeeker = seeker;
            _lastDiag = diag;
            _haveSeeker = true;
            double gimbalNorm = Norm(seeker.GimbalDirBody);
            if (gimbalNorm > 1.0e-9)
            {
                Vec3d gUnit = new(seeker.GimbalDirBody.X / gimbalNorm, seeker.GimbalDirBody.Y / gimbalNorm, seeker.GimbalDirBody.Z / gimbalNorm);
                double offBoresightDeg = Math.Acos(Math.Clamp(gUnit.X, -1.0, 1.0)) * DegreesPerRadian;
                if (offBoresightDeg > _runningPeakGimbalOffBoresightDeg)
                {
                    _runningPeakGimbalOffBoresightDeg = offBoresightDeg;
                }

                if (_havePreviousGimbal)
                {
                    double dot = Math.Clamp((gUnit.X * _previousGimbalDirBody.X) + (gUnit.Y * _previousGimbalDirBody.Y) + (gUnit.Z * _previousGimbalDirBody.Z), -1.0, 1.0);
                    double slewDegS = Math.Acos(dot) * DegreesPerRadian / Dt;
                    if (slewDegS > _runningPeakGimbalSlewDegS)
                    {
                        _runningPeakGimbalSlewDegS = slewDegS;
                    }
                }

                _previousGimbalDirBody = gUnit;
                _havePreviousGimbal = true;
            }

            double losRateDegS = Norm(seeker.LosRateWorldRadps) * DegreesPerRadian;
            if (losRateDegS > _runningPeakLosRateDegS)
            {
                _runningPeakLosRateDegS = losRateDegS;
            }

            if (diag.GimbalAtLimit)
            {
                _consecGimbalLimitTicks++;
                if (_consecGimbalLimitTicks >= SustainedLimitTicks)
                {
                    _runningSustainedGimbalLimit = true;
                }
            }
            else
            {
                _consecGimbalLimitTicks = 0;
            }

            if (diag.SlewSaturated)
            {
                _consecSlewSatTicks++;
                if (_consecSlewSatTicks >= SustainedLimitTicks)
                {
                    _runningSustainedSlewSat = true;
                }
            }
            else
            {
                _consecSlewSatTicks = 0;
            }

            if (diag.SaturationBreak || diag.InertialCoastBySaturation)
            {
                _runningEverSatBreak |= diag.SaturationBreak;
                _lastSatEventTimeS = _world.Tick * Dt;
            }

            _everCoastSat |= diag.InertialCoastBySaturation;
            _everCoastNcc |= diag.InertialCoastByNcc;
            _everResolved |= diag.ResolvedRegime;
            _everMaxCoastTriggers = Math.Max(_everMaxCoastTriggers, checked((int)seeker.CoastTriggerCount));
            if (seeker.Phase == IrSeekerPhase.Locked)
            {
                _everLocked = true;
                if (_firstLockTimeS < 0.0)
                {
                    _firstLockTimeS = _world.Tick * Dt;
                }
            }

            if (seeker.Phase == IrSeekerPhase.Coasting)
            {
                if (diag.InertialCoastBySaturation || (seeker.Iir.InertialCoastActive && seeker.Iir.CoastBySaturation))
                {
                    _activeCoastSat = true;
                    _activeCoastNcc = false;
                }
                else if (diag.InertialCoastByNcc || (seeker.Iir.InertialCoastActive && seeker.Iir.CoastByNcc))
                {
                    _activeCoastNcc = true;
                    _activeCoastSat = false;
                }
            }
            else
            {
                _activeCoastSat = false;
                _activeCoastNcc = false;
            }

            if (_options.DircmPod && _dircmStarted && !_dircmReleased && diag.FrameUpdated && diag.InertialCoasting)
            {
                _dircmCoastFrames++;
                if (_dircmCoastFrames >= 3)
                {
                    _world.ClearDircmCue(_pod);
                    _dircmReleased = true;
                }
            }
            else if (_options.DircmPod && !_dircmStarted && seeker.Phase == IrSeekerPhase.Locked && diag.Tone)
            {
                _dircmStarted = true;
            }
        }
        if (_world.TryGetOrdnanceState(_missile, out OrdnanceState missile, out OrdnanceGuidanceState guidance))
        {
            _lastMissile = missile;
            _lastGuidance = guidance;
            _haveGuidance = true;
            double cmdRate = Math.Sqrt((guidance.CmdRatePitchRadps * guidance.CmdRatePitchRadps) + (guidance.CmdRateYawRadps * guidance.CmdRateYawRadps));
            if (cmdRate > _runningPeakCmdRateRadps)
            {
                _runningPeakCmdRateRadps = cmdRate;
            }

            if (Math.Abs(guidance.FinPitchRad) >= FinMaxNearRad || Math.Abs(guidance.FinYawRad) >= FinMaxNearRad)
            {
                _runningEverFinSaturated = true;
            }

            if (_havePreviousMissileState)
            {
                var g = SpecificLoadG(missile.VelocityMps, _previousMissileVelocityMps, _previousMissileAttitude);
                _currentMissileLateralGLoad = g.Lateral;
                _peakMissileGLoad = Math.Max(_peakMissileGLoad, g.Total);
                _peakMissileLateralGLoad = Math.Max(_peakMissileLateralGLoad, g.Lateral);
            }
            _previousMissileVelocityMps = missile.VelocityMps;
            _previousMissileAttitude = missile.BodyToWorld;
            _havePreviousMissileState = true;
        }

        if (_world.TryGetAirframeState(_target, out FlightState target, out SubsystemKills kills))
        {
            _lastTarget = target;
            _targetKills = kills;
            double absRollRate = Math.Abs(target.BodyRatesRadps.X);
            if (absRollRate > _peakTargetRollRateRadps)
            {
                _peakTargetRollRateRadps = absRollRate;
            }
            if (_havePreviousTargetState)
            {
                var g = SpecificLoadG(target.VelocityMps, _previousTargetVelocityMps, _previousTargetAttitude);
                _peakPlaneGLoad = Math.Max(_peakPlaneGLoad, g.Total);
                _peakPlaneNormalGLoad = Math.Max(_peakPlaneNormalGLoad, g.Normal);
            }
            _previousTargetVelocityMps = target.VelocityMps;
            _previousTargetAttitude = target.BodyToWorld;
            _havePreviousTargetState = true;
            if ((kills & SubsystemKills.AirframeDestroyed) != 0)
            {
                _targetDestroyed = true;
            }
        }

        if (_world.TryGetHybridGncEstimate(_missile, out HybridGncEstimate hybrid))
        {
            _lastHybrid = hybrid;
            _haveHybrid = true;
        }

        if (_world.TryGetOrdnanceNavState(_missile, out OrdnanceNavState nav))
        {
            _lastNav = nav;
            _haveNav = true;
        }

        if (_options.DircmPod && _world.TryGetDircmBeam(_pod, out DircmBeam beam))
        {
            _lastBeam = beam;
            _haveDircmBeam = true;
        }

        if (WorldRasterizerField.GetValue(_world) is CpuIirRasterizer rasterizer)
        {
            rasterizer.CopyLastFrameTo(_frame);
        }
        UpdateFrameMinMax();

        if (_world.Entities.IsAlive(_missile) && _world.Entities.IsAlive(_target))
        {
            double range = Distance(_lastMissile.PositionM, _lastTarget.PositionM);
            _rangeM = range;
            if (range < _minRangeM)
            {
                _minRangeM = range;
                _cpaTimeS = _world.Tick * Dt;
                // Latch pre-CPA peaks so post-CPA fly-by spikes never pollute failure classification.
                _cpaPeakGimbalOffBoresightDeg = _runningPeakGimbalOffBoresightDeg;
                _cpaPeakGimbalSlewDegS = _runningPeakGimbalSlewDegS;
                _cpaPeakLosRateDegS = _runningPeakLosRateDegS;
                _cpaPeakCmdRateRadps = _runningPeakCmdRateRadps;
                _cpaPeakMissileLateralGLoad = _peakMissileLateralGLoad;
                _cpaMissileSpeedMps = Norm(_lastMissile.VelocityMps);
                _cpaMissileLateralGLoad = _currentMissileLateralGLoad;
                _cpaEverFinSaturated = _runningEverFinSaturated;
                _cpaSustainedGimbalLimit = _runningSustainedGimbalLimit;
                _cpaSustainedSlewSat = _runningSustainedSlewSat;
                _cpaEverSatBreak = _runningEverSatBreak;
                _cpaLastSatEventTimeS = _lastSatEventTimeS;
                _cpaActiveCoastSat = _activeCoastSat;
            }

            if (_lastDiag.FrameUpdated)
            {
                _truthFrames.Add(ClassifyTruthFrame(_world.Tick * Dt));
            }
        }

        _flareDots.Clear();
        foreach (EntityHandle flare in _flareHandles)
        {
            if (_world.TryGetBallisticState(flare, out BallisticState fs) && fs.Active)
            {
                _flareDots.Add((fs.PositionM.X, fs.PositionM.Y, fs.PositionM.Z, Math.Clamp(fs.Intensity, 0.05, 1.0)));
            }
        }

        if (!_world.Entities.IsAlive(_missile) && !_finished)
        {
            // Defensive completion path: a despawn normally arrives with FuzeTriggered in the ring.
            _finished = true;
        }
    }

    private TruthFrameSample ClassifyTruthFrame(double timeS)
    {
        IrSeekerPhase phase = _lastSeeker.Phase;
        bool trackingPhase = phase is IrSeekerPhase.Locked or IrSeekerPhase.Coasting;
        bool missMemory = trackingPhase && _lastSeeker.Iir.BlobMissFrames > 0;
        if (!trackingPhase || !_lastDiag.Tone || missMemory)
        {
            return new TruthFrameSample(timeS, TruthTrackClass.Untracked, missMemory);
        }

        Vec3d gimbalWorld = FrameRotation.Rotate(_lastMissile.BodyToWorld, _lastSeeker.GimbalDirBody);
        if (!(Norm(gimbalWorld) > 1.0e-12))
        {
            return new TruthFrameSample(timeS, TruthTrackClass.Untracked, false);
        }

        double targetErrorDeg = TruthAngleDeg(gimbalWorld, Relative(_lastTarget.PositionM, _lastMissile.PositionM));
        double nearestFlareErrorDeg = double.PositiveInfinity;
        foreach (EntityHandle flare in _flareHandles)
        {
            if (!_world.TryGetBallisticState(flare, out BallisticState ballistic) || !ballistic.Active)
            {
                continue;
            }

            double errorDeg = TruthAngleDeg(gimbalWorld, Relative(ballistic.PositionM, _lastMissile.PositionM));
            if (errorDeg < nearestFlareErrorDeg)
            {
                nearestFlareErrorDeg = errorDeg;
            }
        }

        TruthTrackClass classification = targetErrorDeg <= TruthTrackConeDeg && targetErrorDeg <= nearestFlareErrorDeg
            ? TruthTrackClass.Target
            : nearestFlareErrorDeg <= TruthTrackConeDeg
                ? TruthTrackClass.Flare
                : TruthTrackClass.Untracked;
        return new TruthFrameSample(timeS, classification, false);
    }

    private static double TruthAngleDeg(Vec3d first, Vec3d second)
    {
        double firstNorm = Norm(first);
        double secondNorm = Norm(second);
        if (!(firstNorm > 1.0e-12) || !(secondNorm > 1.0e-12))
        {
            return double.NaN;
        }

        double cosine = ((first.X * second.X) + (first.Y * second.Y) + (first.Z * second.Z)) / (firstNorm * secondNorm);
        return Math.Acos(Math.Clamp(cosine, -1.0, 1.0)) * DegreesPerRadian;
    }

    private void UpdateFrameMinMax()
    {
        float mn = float.PositiveInfinity;
        float mx = float.NegativeInfinity;
        for (int i = 0; i < _frame.Length; i++)
        {
            float v = _frame[i];
            if (!float.IsFinite(v))
            {
                v = 0.0f;
                _frame[i] = 0.0f;
            }

            if (v < mn) mn = v;
            if (v > mx) mx = v;
        }

        _minVal = float.IsFinite(mn) ? mn : 0.0;
        _maxVal = float.IsFinite(mx) ? mx : 0.0;
    }

    /// <summary>Deterministic headless entry point for a named quick preset.</summary>
    public HeadlessResult RunHeadless(string scenario, IirCapabilityFlags caps)
    {
        Preset preset = ResolvePreset(scenario);
        _scenario = preset.Key;
        _options = preset.Options;
        return RunHeadlessCore(caps);
    }

    /// <summary>Deterministic headless entry point for any modular option combination.</summary>
    public HeadlessResult RunHeadless(ScenarioOptions options, IirCapabilityFlags caps)
    {
        _scenario = "custom";
        _options = options;
        return RunHeadlessCore(caps);
    }

    private HeadlessResult RunHeadlessCore(IirCapabilityFlags caps)
    {
        _caps = caps & IirCapabilityFlags.DefinedMask;
        Reset();
        int maxTicks = (int)Math.Ceiling(MaxDurationS / Dt);
        while (!_finished && _world.Tick < (ulong)maxTicks)
        {
            AdvanceTick();
        }

        int renderedFrames = 0;
        int targetTrackFrames = 0;
        int flareLockFrames = 0;
        int missMemoryFrames = 0;
        int terminalRenderedFrames = 0;
        int terminalTargetTrackFrames = 0;
        int terminalFlareLockFrames = 0;
        double terminalStartS = Math.Max(0.0, _cpaTimeS - TerminalWindowS);
        foreach (TruthFrameSample sample in _truthFrames)
        {
            // Frame cadence includes post-CPA coasting; terminal metrics stop at closest approach.
            if (sample.TimeS > _cpaTimeS + 1.0e-9)
            {
                continue;
            }

            renderedFrames++;
            bool inTerminal = sample.TimeS >= terminalStartS - 1.0e-9;
            if (inTerminal)
            {
                terminalRenderedFrames++;
            }

            if (sample.MissMemory)
            {
                missMemoryFrames++;
            }

            switch (sample.Class)
            {
                case TruthTrackClass.Target:
                    targetTrackFrames++;
                    if (inTerminal)
                    {
                        terminalTargetTrackFrames++;
                    }
                    break;
                case TruthTrackClass.Flare:
                    flareLockFrames++;
                    if (inTerminal)
                    {
                        terminalFlareLockFrames++;
                    }
                    break;
            }
        }

        int untrackedFrames = renderedFrames - targetTrackFrames - flareLockFrames;
        double targetTrackFraction = renderedFrames > 0 ? (double)targetTrackFrames / renderedFrames : 0.0;
        double flareLockFraction = renderedFrames > 0 ? (double)flareLockFrames / renderedFrames : 0.0;
        double terminalTargetTrackFraction = terminalRenderedFrames > 0 ? (double)terminalTargetTrackFrames / terminalRenderedFrames : 0.0;
        double terminalFlareLockFraction = terminalRenderedFrames > 0 ? (double)terminalFlareLockFrames / terminalRenderedFrames : 0.0;

        // Diagnostic miss causes use pre-CPA telemetry and sustained truth-directed tracking.
        // Priority order prevents a secondary symptom from masking the primary cause.
        bool dircmTerminalEffect = _options.DircmPod &&
            (_cpaActiveCoastSat || ((_cpaEverSatBreak || _everCoastSat) && _cpaLastSatEventTimeS >= terminalStartS && terminalTargetTrackFraction < TruthOnTargetMinFraction));
        bool flareSeduced = (flareLockFrames > targetTrackFrames && flareLockFraction >= TruthFlareSeductionMinFraction) ||
            (terminalFlareLockFraction >= TruthTerminalFlareMinFraction && terminalFlareLockFraction > terminalTargetTrackFraction);
        bool lowEnergy = _cpaMissileSpeedMps > 0.0 && _cpaMissileSpeedMps < LowEnergySpeedMps;
        double dynamicPressurePa = 0.5 * EncounterAirDensityKgM3 * _cpaMissileSpeedMps * _cpaMissileSpeedMps;
        double availableAeroG = Math.Min(MissileStructuralMaxG, (dynamicPressurePa * MissileRefAreaM2 * MissileCnMax) / (MissileDryMassKg * GravityMps2));
        double cpaGLimitThresholdG = availableAeroG > 0.0 ? Math.Min(MissileGLimitCpaG, 0.65 * availableAeroG) : MissileGLimitCpaG;
        double peakGLimitThresholdG = availableAeroG > 0.0 ? Math.Min(MissileGLimitNearG, 0.80 * availableAeroG) : MissileGLimitNearG;
        bool seekerRateLoss = terminalTargetTrackFraction < TruthOnTargetMinFraction &&
            (_cpaSustainedGimbalLimit || _cpaSustainedSlewSat || (_everLocked && _cpaPeakLosRateDegS >= HighLosRateDegS));
        bool fuzeGeometryMiss = _minRangeM <= ProximityRadiusM && !_exploded && !_targetDestroyed;
        bool gSaturated = _cpaPeakMissileLateralGLoad >= peakGLimitThresholdG || _cpaMissileLateralGLoad >= cpaGLimitThresholdG || _cpaEverFinSaturated;
        bool cleanTerminalTrack = targetTrackFraction >= TruthOnTargetMinFraction && terminalTargetTrackFraction >= TruthOnTargetMinFraction;

        string outcome;
        string failureDetail;
        if (_targetDestroyed)
        {
            outcome = "Hit";
            failureDetail = "hit";
        }
        else if (_exploded)
        {
            outcome = "Hit_Sublethal";
            failureDetail = string.Create(CultureInfo.InvariantCulture, $"fuze_min={_minRangeM:F1}m_kills={_targetKills}");
        }
        else if (_batteryExpired)
        {
            outcome = "Miss_BatteryExpired";
            failureDetail = "battery_expired";
        }
        else if (dircmTerminalEffect)
        {
            outcome = "Miss_DircmSaturation";
            failureDetail = _cpaActiveCoastSat ? "dircm_coast_at_cpa" : "dircm_sat_terminal";
        }
        else if (flareSeduced)
        {
            outcome = "Miss_FlareSeduced";
            failureDetail = string.Create(CultureInfo.InvariantCulture, $"flare={flareLockFraction:F2}_termFlare={terminalFlareLockFraction:F2}");
        }
        else if (lowEnergy)
        {
            outcome = "Miss_LowEnergy";
            failureDetail = string.Create(CultureInfo.InvariantCulture, $"cpa_v={_cpaMissileSpeedMps:F0}mps");
        }
        else if (seekerRateLoss)
        {
            outcome = "Miss_SeekerRate";
            failureDetail = _cpaSustainedGimbalLimit
                ? string.Create(CultureInfo.InvariantCulture, $"gimbal_limit={_cpaPeakGimbalOffBoresightDeg:F1}deg")
                : _cpaSustainedSlewSat
                    ? string.Create(CultureInfo.InvariantCulture, $"slew_sat={_cpaPeakGimbalSlewDegS:F1}deg/s")
                    : string.Create(CultureInfo.InvariantCulture, $"losRate={_cpaPeakLosRateDegS:F1}deg/s_term={terminalTargetTrackFraction:F2}");
        }
        else if (fuzeGeometryMiss)
        {
            outcome = "Miss_FuzeGeometry";
            failureDetail = string.Create(CultureInfo.InvariantCulture, $"min={_minRangeM:F2}m_cpaLatG={_cpaMissileLateralGLoad:F1}_term={terminalTargetTrackFraction:F2}");
        }
        else if (cleanTerminalTrack && gSaturated)
        {
            outcome = "Miss_G_Limited";
            failureDetail = string.Create(CultureInfo.InvariantCulture, $"cpaLatG={_cpaMissileLateralGLoad:F1}_pkLatG={_cpaPeakMissileLateralGLoad:F1}_availG={availableAeroG:F1}_finSat={(_cpaEverFinSaturated ? 1 : 0)}");
        }
        else if (cleanTerminalTrack)
        {
            outcome = "Miss_OnTarget";
            failureDetail = string.Create(CultureInfo.InvariantCulture, $"tracked={targetTrackFraction:F2}_term={terminalTargetTrackFraction:F2}_min={_minRangeM:F1}m");
        }
        else
        {
            outcome = "Miss_LostTrack";
            failureDetail = !_everLocked ? "never_locked" : string.Create(CultureInfo.InvariantCulture, $"track={targetTrackFraction:F2}_term={terminalTargetTrackFraction:F2}");
        }

        return new HeadlessResult(
            _exploded,
            _targetDestroyed,
            (_targetDestroyed || _exploded) ? _targetKills.ToString() : "None",
            _minRangeM,
            _minRangeM,
            _world.Tick * Dt,
            _everCoastSat,
            _everCoastNcc,
            _flareHandles.Count,
            _everLocked,
            _everResolved,
            _everMaxCoastTriggers,
            _exploded ? _terminalMissileSpeedMps : Norm(_lastMissile.VelocityMps),
            _peakTargetRollRateRadps,
            _firstFlareReleaseS,
            _peakMissileGLoad,
            _peakPlaneGLoad,
            _cpaPeakMissileLateralGLoad,
            _peakPlaneNormalGLoad,
            outcome,
            _cpaTimeS,
            renderedFrames,
            targetTrackFrames,
            flareLockFrames,
            untrackedFrames,
            missMemoryFrames,
            targetTrackFraction,
            flareLockFraction,
            _batteryExpired,
            failureDetail,
            _cpaMissileSpeedMps,
            _cpaMissileLateralGLoad,
            _cpaPeakGimbalOffBoresightDeg,
            _cpaPeakGimbalSlewDegS,
            _cpaPeakLosRateDegS,
            _cpaPeakCmdRateRadps,
            _cpaEverFinSaturated,
            terminalTargetTrackFraction);
    }

    /// <summary>Headless frame-by-frame diagnostic used to tune viewer-owned scenarios.</summary>
    public IEnumerable<string> RunTrace(string scenario, IirCapabilityFlags caps)
    {
        Preset preset = ResolvePreset(scenario);
        _scenario = preset.Key;
        _options = preset.Options;
        return RunTraceCore(caps);
    }

    public IEnumerable<string> RunTrace(ScenarioOptions options, IirCapabilityFlags caps)
    {
        _scenario = "custom";
        _options = options;
        return RunTraceCore(caps);
    }

    private List<string> RunTraceCore(IirCapabilityFlags caps)
    {
        _caps = caps & IirCapabilityFlags.DefinedMask;
        Reset();
        int maxTicks = (int)Math.Ceiling(MaxDurationS / Dt);
        var trace = new List<string> { $"OPTIONS {DescribeOptions(_options)}" };
        while (!_finished && _world.Tick < (ulong)maxTicks)
        {
            AdvanceTick();
            if (_lastDiag.FrameUpdated || _exploded)
            {
                string dircm = _options.DircmPod
                    ? $" beamEmit={_lastBeam.Emitting} power={_lastBeam.PowerW:F0} halo={_lastDiag.VeilingGlarePeakWm2:F3} fired={_dircmStarted}/{_dircmReleased} coastFrames={_dircmCoastFrames}"
                    : string.Empty;
                Vec3d tv = _lastTarget.VelocityMps;
                Vec3d wing = FrameRotation.Rotate(_lastTarget.BodyToWorld, new Vec3d(0.0, 1.0, 0.0));
                double bankDeg = Math.Atan2(wing.Z, Math.Sqrt((wing.X * wing.X) + (wing.Y * wing.Y))) / (Math.PI / 180.0);
                Vec3d tf = FrameRotation.Rotate(_lastTarget.BodyToWorld, new Vec3d(1.0, 0.0, 0.0));
                double pitchDeg = Math.Asin(Math.Clamp(tf.Z, -1.0, 1.0)) / (Math.PI / 180.0);
                string thermal = string.Empty;
                if (_lastDiag.FrameUpdated)
                {
                    ThermalSourceProfile[] profiles = (ThermalSourceProfile[]?)ThermalScratchField.GetValue(_world) ?? [];
                    RadiantPrimitive[] primitives = (RadiantPrimitive[]?)PrimitiveScratchField.GetValue(_world) ?? [];
                    if (profiles.Length > 0)
                    {
                        ThermalSourceProfile tp = profiles[0];
                        string primitiveText = string.Join("; ", primitives.Where(p => p.TotalRadiometricIntensityWsr > 0.0).Select(p => string.Create(CultureInfo.InvariantCulture, $"r={p.RadiusM:F2}m A={p.ProjectedAreaM2:F2}m2 opaque={p.IsOpaqueSolid} mwirC={p.GetIntensityWsr(SpectralBand.MwirCont):E2} mwirP={p.GetIntensityWsr(SpectralBand.MwirPlume):E2} swir={p.GetIntensityWsr(SpectralBand.Swir):E2}")));
                        thermal = string.Create(
                            CultureInfo.InvariantCulture,
                            $" thermalProfile(T={tp.AmbientTemperatureK:F1}K M={tp.Mach:F3} throttle={tp.ThrottleLin:F2} engDriven={tp.EnginePowerDriven} dry={tp.EngineDryPowerFrac:F2} ab={tp.EngineAbPowerFrac:F2} noFuel={tp.EngineNoFuel} skinArea={tp.SkinPlanformAreaM2:F1}/{tp.SkinFrontalAreaM2:F1} eps={tp.SkinEmissivity:F2} r={tp.SkinRecoveryFactor:F2} skinT={ThermalSignatureModel.ComputeSkinTemperatureK(tp.AmbientTemperatureK, tp.Mach, tp.SkinRecoveryFactor):F1}K) prims=[{primitiveText}]");
                    }
                }

                trace.Add(string.Create(
                    CultureInfo.InvariantCulture,
                    $"tick={_world.Tick,4} t={_world.Tick * Dt,6:F3}s phase={_lastSeeker.Phase,-9} tone={_lastDiag.Tone,-5} snr={_lastDiag.MaxBlobSnr:F2} blobWm2={_lastDiag.MaxBlobMagnitudeWm2:E2} blobPx={_lastDiag.MaxBlobAreaPx,2} blobs={_lastDiag.CclBlobCount} sat={_lastDiag.SaturationFraction:F3} coastSat={_lastDiag.InertialCoastBySaturation,-5} coastNcc={_lastDiag.InertialCoastByNcc,-5} coast={_lastDiag.InertialCoasting,-5} ncc={_lastDiag.Ncc:F3}/{_lastDiag.NccEvaluated,-5} agc={_lastDiag.AgcGainLin:F3} r={_rangeM:F1}m tgtV=({tv.X,5:F0},{tv.Y,5:F0},{tv.Z,4:F0}) pitch={pitchDeg,6:F1} bank={bankDeg,6:F1} tgtRate=({_lastTarget.BodyRatesRadps.X,5:F2},{_lastTarget.BodyRatesRadps.Y,5:F2},{_lastTarget.BodyRatesRadps.Z,5:F2}) input=({_lastInput.PitchLin:F2},{_lastInput.RollLin:F2},{_lastInput.YawLin:F2}) flares={_flareHandles.Count}{dircm}{thermal}"));
            }
        }

        trace.Add($"END tick={_world.Tick} t={_world.Tick * Dt:F3}s fuze={_exploded} destroyed={_targetDestroyed} batteryExpired={_batteryExpired} minRange={_minRangeM:F2}m flares={_flareHandles.Count} locked={_everLocked} resolved={_everResolved} maxCoastTrig={_everMaxCoastTriggers}");
        return trace;
    }

    public string SerializeFrameJson()
    {
        double phi = Math.PI / 180.0;
        double missileSpeed = Norm(_lastMissile.VelocityMps);
        double targetSpeed = Norm(_lastTarget.VelocityMps);
        double missileMach = SpeedToMach(missileSpeed, _lastMissile.PositionM.Z);
        double targetMach = SpeedToMach(targetSpeed, _lastTarget.PositionM.Z);
        double navDrift = Norm(_lastNav.InsDriftPositionM);
        Vec3d targetPos = _lastTarget.PositionM;
        Vec3d missilePos = _lastMissile.PositionM;
        Vec3d targetForward = FrameRotation.Rotate(_lastTarget.BodyToWorld, new Vec3d(1.0, 0.0, 0.0));
        Vec3d targetWing = FrameRotation.Rotate(_lastTarget.BodyToWorld, new Vec3d(0.0, 1.0, 0.0));
        Vec3d targetUp = FrameRotation.Rotate(_lastTarget.BodyToWorld, new Vec3d(0.0, 0.0, 1.0));
        Vec3d missileForward = FrameRotation.Rotate(_lastMissile.BodyToWorld, new Vec3d(1.0, 0.0, 0.0));
        Vec3d missileUp = FrameRotation.Rotate(_lastMissile.BodyToWorld, new Vec3d(0.0, 0.0, 1.0));
        double targetBankDeg = Math.Atan2(targetWing.Z, Math.Sqrt((targetWing.X * targetWing.X) + (targetWing.Y * targetWing.Y))) / phi;

        var payload = new
        {
            width = CpuIirRasterizer.N,
            height = CpuIirRasterizer.N,
            scenario = _scenario,
            scenarioLabel = _scenario == "custom" ? DescribeOptions(_options) : ResolvePreset(_scenario).Label,
            playing = Playing,
            frameIdx = _haveSeeker ? checked((int)_lastSeeker.Iir.FrameCount) : 0,
            displayFrameIdx = _displayFrameIdx,
            simTimeS = _world.Tick * Dt,
            rangeM = _rangeM,
            minRangeM = _minRangeM,
            phase = _haveSeeker ? _lastSeeker.Phase.ToString() : nameof(IrSeekerPhase.Searching),
            caps = (int)_caps,
            satFrac = _lastDiag.SaturationFraction,
            ncc = _lastDiag.Ncc,
            nccEval = _lastDiag.NccEvaluated,
            coastSat = _activeCoastSat,
            coastNcc = _activeCoastNcc,
            inertialCoast = _haveSeeker && _lastSeeker.Phase == IrSeekerPhase.Coasting,
            coastElapsedS = _lastSeeker.CoastElapsedS,
            blobs = _lastDiag.CclBlobCount,
            centroidU = _lastDiag.TargetCentroidU,
            centroidV = _lastDiag.TargetCentroidV,
            tgoS = _lastDiag.OpticalTgoS,
            tgoValid = _lastDiag.OpticalTgoValid,
            closingSpeedMps = _lastDiag.ClosingSpeedMps,
            closingSource = _lastDiag.ClosingSpeedSource.ToString(),
            agcGain = _lastDiag.AgcGainLin,
            minVal = _minVal,
            maxVal = _maxVal,
            frame = _frame,
            options = new
            {
                aspect = AspectKey(_options.Aspect),
                afterburner = _options.Afterburner,
                flares = FlareKey(_options.Flares),
                behavior = BehaviorKey(_options.Behavior),
                dircmPod = _options.DircmPod,
                label = DescribeOptions(_options),
            },
            flareState = new
            {
                mode = FlareKey(_options.Flares),
                dispensedTotal = _flareHandles.Count,
                active = _flareDots.Count,
                burstsReleased = _burstsReleased,
                triggered = _flareTriggerTimeS >= 0.0,
                triggerTimeS = _flareTriggerTimeS,
                firstReleaseS = _firstFlareReleaseS,
            },
            targetControl = new
            {
                source = "SimWorld.AdvanceSteps -> FlightDynamics.Step",
                throttleLin = _lastInput.ThrottleLin,
                pitchLin = _lastInput.PitchLin,
                rollLin = _lastInput.RollLin,
                yawLin = _lastInput.YawLin,
                headingDeg = Math.Atan2(targetForward.Y, targetForward.X) / phi,
                pitchDeg = Math.Asin(Math.Clamp(targetForward.Z, -1.0, 1.0)) / phi,
                bankDeg = targetBankDeg,
                velocityHeadingDeg = Math.Atan2(_lastTarget.VelocityMps.Y, _lastTarget.VelocityMps.X) / phi,
                rollRateDegS = _lastTarget.BodyRatesRadps.X / phi,
                pitchRateDegS = _lastTarget.BodyRatesRadps.Y / phi,
                yawRateDegS = _lastTarget.BodyRatesRadps.Z / phi,
            },
            guidance = new
            {
                source = "SimWorld.AdvanceSteps -> OrdnanceDynamics.StepGuided",
                initialized = _haveGuidance && _lastGuidance.GuidanceInitialized,
                activeNavSensors = _haveGuidance ? _lastGuidance.ActiveNavSensors.ToString() : "None",
                jammedNavMask = _haveGuidance ? ((NavSensorMask)_lastGuidance.JammedMask).ToString() : "None",
                cmdRatePitchDegS = _lastGuidance.CmdRatePitchRadps / phi,
                cmdRateYawDegS = _lastGuidance.CmdRateYawRadps / phi,
                finPitchDeg = _lastGuidance.FinPitchRad / phi,
                finYawDeg = _lastGuidance.FinYawRad / phi,
                tvcPitchDeg = _lastGuidance.TvcPitchRad / phi,
                tvcYawDeg = _lastGuidance.TvcYawRad / phi,
                guidanceElapsedS = _lastGuidance.GuidanceElapsedS,
                hobsLatched = _lastGuidance.HobsLatched,
                missileSpeedMps = missileSpeed,
                missileMach = missileMach,
                targetSpeedMps = targetSpeed,
                targetMach = targetMach,
                hybridValid = _haveHybrid && _lastHybrid.Valid,
                fusedChannelCount = _lastHybrid.FusedChannelCount,
                activeSourceSlot = _lastHybrid.ActiveSourceSlot,
                fusedLosRateRadps = _lastHybrid.LosRateRadps,
                timeToGoS = _lastHybrid.TimeToGoS,
                navInsDriftM = navDrift,
                navGnssAided = _haveNav && _lastNav.GnssAided,
                targetDestroyed = _targetDestroyed,
                targetKills = _targetKills.ToString(),
                batteryExpired = _batteryExpired,
                flightTimeS = _lastMissile.FlightTimeS,
            },
            scene = new
            {
                missile = new
                {
                    x = missilePos.X,
                    y = missilePos.Y,
                    z = missilePos.Z,
                    vx = _lastMissile.VelocityMps.X,
                    vy = _lastMissile.VelocityMps.Y,
                    vz = _lastMissile.VelocityMps.Z,
                    attitude = new
                    {
                        forward = new { x = missileForward.X, y = missileForward.Y, z = missileForward.Z },
                        up = new { x = missileUp.X, y = missileUp.Y, z = missileUp.Z },
                    },
                },
                target = new
                {
                    x = targetPos.X,
                    y = targetPos.Y,
                    z = targetPos.Z,
                    vx = _lastTarget.VelocityMps.X,
                    vy = _lastTarget.VelocityMps.Y,
                    vz = _lastTarget.VelocityMps.Z,
                    attitude = new
                    {
                        forward = new { x = targetForward.X, y = targetForward.Y, z = targetForward.Z },
                        up = new { x = targetUp.X, y = targetUp.Y, z = targetUp.Z },
                    },
                },
                losDir = new
                {
                    x = _lastSeeker.LosDirWorld.X,
                    y = _lastSeeker.LosDirWorld.Y,
                    z = _lastSeeker.LosDirWorld.Z,
                },
                losLen = _rangeM,
                dircm = _haveDircmBeam && _lastBeam.Emitting,
                dircmPos = _options.DircmPod && _pod != default
                    ? PodPosition(out _, out _, out _)
                    : null,
                flares = _flareDots.Select(f => new { x = f.X, y = f.Y, z = f.Z, burn = f.Burn }).ToArray(),
            },
            lethality = new
            {
                exploded = _exploded,
                planeHit = _targetDestroyed,
                batteryExpired = _batteryExpired,
                kills = _targetKills.ToString(),
                cpaM = _minRangeM,
                energyJ = 0.0,
                detX = _explosionPos.X,
                detY = _explosionPos.Y,
                detZ = _explosionPos.Z,
                postFrames = _postExplosionFrames,
                fuzeReason = _fuzeReason.ToString(),
            },
        };
        return System.Text.Json.JsonSerializer.Serialize(payload);
    }

    private object? PodPosition(out double x, out double y, out double z)
    {
        x = y = z = 0.0;
        if (!_options.DircmPod || !_world.TryGetOrdnanceState(_pod, out OrdnanceState podState, out _))
        {
            return null;
        }

        x = podState.PositionM.X;
        y = podState.PositionM.Y;
        z = podState.PositionM.Z;
        return new { x, y, z };
    }

    // Proper acceleration = inertial acceleration minus gravity = net non-gravitational force / mass.
    // Measured from consecutive real SimWorld velocities; attitude is the pre-step force attitude.
    private static (double Total, double Lateral, double Normal) SpecificLoadG(
        Vec3d velocityNow, Vec3d velocityPrevious, Quatd forceBodyToWorld)
    {
        Vec3d inertialAcceleration = new(
            (velocityNow.X - velocityPrevious.X) / Dt,
            (velocityNow.Y - velocityPrevious.Y) / Dt,
            (velocityNow.Z - velocityPrevious.Z) / Dt);
        Vec3d properAcceleration = new(inertialAcceleration.X, inertialAcceleration.Y, inertialAcceleration.Z + StandardGravityMps2);
        Vec3d body = FrameRotation.Rotate(FrameRotation.Inverse(forceBodyToWorld), properAcceleration);
        return (
            Norm(properAcceleration) / StandardGravityMps2,
            Math.Sqrt((body.Y * body.Y) + (body.Z * body.Z)) / StandardGravityMps2,
            Math.Abs(body.Z) / StandardGravityMps2);
    }

    private static double SpeedToMach(double speedMps, double altitudeM)
    {
        double h = Math.Clamp(altitudeM, 0.0, 11000.0);
        double tempK = 288.15 - (0.0065 * h);
        double soundMps = Math.Sqrt(1.4 * 287.05287 * tempK);
        return soundMps > 1e-6 ? speedMps / soundMps : 0.0;
    }

    private static Vec3d Relative(Vec3d to, Vec3d from) => new(to.X - from.X, to.Y - from.Y, to.Z - from.Z);

    private static double Norm(Vec3d v) => Math.Sqrt((v.X * v.X) + (v.Y * v.Y) + (v.Z * v.Z));

    private static double Distance(Vec3d a, Vec3d b) => Norm(Relative(a, b));
}
