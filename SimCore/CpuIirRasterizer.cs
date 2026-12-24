using System;
using System.Numerics;
using SimCore.Contracts;

namespace SimCore;

/// <summary>
/// Strictly portable, deterministic, zero-allocation 64x64 CPU imaging-infrared rasterizer and
/// tracker. No x64-only SIMD intrinsics are used: every stage is plain scalar IEEE-754 float/double
/// arithmetic in a fixed order so twin runs and different CPU architectures produce bit-identical
/// frames, state hashes and published tracks.
/// <para>
/// Pipeline: 4x4 coarse background rays with bilinear upsample; one blind optical-path query per
/// in-FOV range cluster; (range, index)-sorted opaque solids (sub-pixel 2x2 energy-conserving
/// bilinear splat or top-left scanline); additive non-Z-writing plumes/flares; causal DIRCM/sun
/// CMOS ROIC radial veiling glare; separable 3x3 [0.25,0.5,0.25] PSF; deterministic xoshiro128+
/// three-uniform CLT Gaussian BLIP/read noise; optional AGC integration compression and E_sat clamp;
/// optional separable 9x9 local high-pass; stride-4 Quickselect median/MAD; ulong[64] bitmask CCL;
/// point-regime kinematic/8-slot persistence tracking; resolved-regime 9x9 silhouette NCC with
/// clean-frame EMA adaptation; live ImuIns terminal coast and optical-expansion t_go.
/// </para>
/// </summary>
public sealed class CpuIirRasterizer : IIirRasterizer
{
    public const int N = 64;
    public const int PixelCount = N * N;
    public const int BackgroundGridSize = 4;
    public const int BackgroundSampleCount = BackgroundGridSize * BackgroundGridSize;
    public const int MaxCclBlobs = 16;
    public const int MaxPointTracks = 8;
    public const double ResolvedDiameterPx = 3.5;
    public const double OpticalExpansionMinDiameterPx = 4.0;
    public const double SaturationBreakFraction = 0.60;
    // Noise is a bounded three-uniform CLT (hard support +/-3 sigma), so a 12-MAD
    // (approximately 12-sigma for pure read noise) peak threshold gives near-zero false
    // alarms and a sharp range roll-off while preserving sensitivity to sub-pixel points.
    public const double ThresholdMads = 12.0;
    public const double MadToSigma = 1.4826;
    public const double KinematicGatePx = 4.0;
    public const double PointTrackGatePx = 5.0;
    public const double CoastReacquisitionUncertaintyHalfFovFraction = 3.0 / 16.0;
    public const double CoastReacquisitionAngularAccelerationRadps2 = 0.25;
    public const double MinTgoS = 0.05;
    public const double MaxTgoS = 30.0;
    public const double MaxInertialCoastS = 10.0;
    public const double TemplateAdaptMinNcc = 0.80;
    public const double TemplateAdaptMaxSaturation = 0.10;
    public const double TemplateAdaptMaxBrightnessRatio = 1.5;
    public const double AgcMinimumGainLin = 0.02;
    public const double BackgroundProbeRangeM = 40_000.0;
    private const double Pi = Math.PI;
    private const float Epsilon = 1e-20f;
    private const double MinimumSpectralRatioDenominator = 1e-20;

    [ThreadStatic]
    private static CpuIirRasterizer? t_shared;

    private readonly float[] _radBuf = new float[PixelCount];
    private readonly float[] _zBuf = new float[PixelCount];
    private readonly float[] _blurScratch = new float[PixelCount];
    private readonly float[] _residualBuf = new float[PixelCount];
    private readonly float[] _spectralBuf = new float[PixelCount];
    private readonly float[] _spectralScratch = new float[PixelCount];
    private readonly ulong[] _mask = new ulong[N];
    private readonly ulong[] _maskNeg = new ulong[N];
    private readonly int[] _labels = new int[PixelCount];
    private readonly int[] _queue = new int[PixelCount];
    private readonly float[] _samples = new float[256];
    private readonly float[] _work = new float[256];
    private readonly float[] _madScratch = new float[256];
    private readonly float[] _patch = new float[81];
    private readonly IirBlob[] _blobs = new IirBlob[MaxCclBlobs];
    private readonly IirBlobTrack[] _activeTracks = new IirBlobTrack[MaxPointTracks];
    private readonly int[] _blobTrackSlot = new int[MaxCclBlobs];
    private readonly int[] _trackBlob = new int[MaxPointTracks];

    private IirProjectedPrimitive[] _projected = new IirProjectedPrimitive[256];
    private int[] _projectedGroup = new int[256];
    private IirGroupPath[] _groupPaths = new IirGroupPath[256];
    private float[] _bgMwir = new float[BackgroundSampleCount];
    private float[] _bgSwir = new float[BackgroundSampleCount];

    private int _blobCount;
    private int _backgroundRayCount;
    private int _clusterPathQueryCount;
    private double _veilingGlarePeakWm2;
    private double _sunGlarePeakWm2;
    private double _frameMedian;
    private double _frameSigma;
    private double _frameThreshold;
    private bool _dualBandActive;
    private Gen4IirDiagnostics _frameDiag;

    /// <summary>NCC sampling step used by the last accepted resolved lock (internal diagnostic for tests).</summary>
    internal double LastNccStepPx { get; private set; }

    public CpuIirRasterizer()
    {
    }

    public int Width => N;

    public int Height => N;

    /// <summary>Thread-local preallocated rasterizer for standalone <see cref="IrSeekerKernel.Evaluate"/> calls.</summary>
    public static CpuIirRasterizer Shared => t_shared ??= new CpuIirRasterizer();

    /// <summary>Most recently rasterized post-noise, post-clamp 64x64 radiance frame, W/m^2 per pixel.</summary>
    public ReadOnlySpan<float> FrameRadiance => _radBuf;

    public int CopyLastFrameTo(Span<float> destination)
    {
        int count = Math.Min(destination.Length, PixelCount);
        _radBuf.AsSpan(0, count).CopyTo(destination);
        return count;
    }

    public bool Rasterize(
        in IrSeekerSpec spec,
        in Gen4IirState prior,
        ReadOnlySpan<RadiantPrimitive> primitives,
        ReadOnlySpan<DircmBeam> dircmBeams,
        in OpticalEnvironment environment,
        Vec3d sensorPositionM,
        Vec3d sensorVelocityMps,
        Quatd sensorBodyToWorld,
        double simTimeS,
        double dt,
        bool digitalHybridGnc,
        bool imuInsActive,
        Span<float> frameOutput,
        out Gen4IirState nextState,
        out Gen4IirDiagnostics diagnostics)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(environment);
        spec.Validate();
        if (!IsFinite(sensorPositionM) || !IsFinite(sensorVelocityMps) || !double.IsFinite(simTimeS) || !double.IsFinite(dt) || dt < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(dt), "Sensor state and time must be finite and dt must be finite and nonnegative.");
        }

        Quatd q = NormalizeQuaternion(sensorBodyToWorld);
        Quatd qInv = Conjugate(q);

        Gen4IirState state = prior.Initialized ? prior : Gen4IirKernel.InitializeState(spec, 0UL, 0);
        // A zero-length tick advances no time, so every call renders (matching Gen 1-3 dt == 0
        // no-op elapsed-time behavior) instead of evaluating an infinite cadence period.
        int period = dt > 0.0 ? Math.Max(1, (int)Math.Round(1.0 / (spec.FpaUpdateHz * dt))) : 1;
        // A zero-length tick always renders, even when a preceding dt > 0 call stopped
        // mid-cadence with a pending skip count (and even when the phase offset is nonzero).
        int remaining = dt == 0.0 ? 0 : (state.TickCount == 0 ? state.CadencePhaseOffsetTicks % period : state.CadenceTicksRemaining);
        state = state with
        {
            Initialized = true,
            TickCount = state.TickCount + 1,
            SimTimeS = simTimeS,
            LastDtS = dt,
            CadencePeriodTicks = period,
            CadencePhaseOffsetTicks = state.CadencePhaseOffsetTicks,
        };

        if (remaining > 0)
        {
            nextState = PropagateSkippedFrame(in spec, state, q, qInv, sensorVelocityMps, dt, remaining - 1, digitalHybridGnc, imuInsActive);
            diagnostics = DiagnosticsFromState(nextState, tone: nextState.Phase is IrSeekerPhase.Locked or IrSeekerPhase.Coasting, frameUpdated: false);
            if (frameOutput.Length > 0)
            {
                CopyLastFrameTo(frameOutput);
            }

            return false;
        }

        bool rendered = RenderFrame(in spec, state, primitives, dircmBeams, in environment, sensorPositionM, sensorVelocityMps, q, qInv,
            simTimeS, dt, digitalHybridGnc, imuInsActive, out Gen4IirState next);
        nextState = next with { CadenceTicksRemaining = period - 1 };
        diagnostics = DiagnosticsFromState(nextState, tone: nextState.Phase is IrSeekerPhase.Locked or IrSeekerPhase.Coasting, frameUpdated: rendered);
        if (frameOutput.Length > 0)
        {
            CopyLastFrameTo(frameOutput);
        }

        return rendered;
    }

    private static Gen4IirState PropagateSkippedFrame(
        in IrSeekerSpec spec,
        Gen4IirState state,
        Quatd q,
        Quatd qInv,
        Vec3d sensorVelocityMps,
        double dt,
        int remaining,
        bool digitalHybridGnc,
        bool imuInsActive)
    {
        Gen4IirState s = state with { CadenceTicksRemaining = Math.Max(0, remaining) };
        bool coastAllowed = IsCoastAuthorized(in spec, digitalHybridGnc, imuInsActive);
        if (s.Phase == IrSeekerPhase.Coasting && !coastAllowed)
        {
            s = ResetTrackState(s) with
            {
                Phase = IrSeekerPhase.Lost,
                TickCount = s.TickCount,
                BreakLockCount = s.BreakLockCount + 1,
            };
            return s;
        }

        if (s.Phase is IrSeekerPhase.Locked or IrSeekerPhase.Coasting && !IsZero(s.LosDirWorld))
        {
            Vec3d priorGimbal = IsZero(s.GimbalDirBody) ? new Vec3d(1, 0, 0) : NormalizeOrZero(s.GimbalDirBody);
            Vec3d rate = ClampRate(s.LosRateWorldRadps, spec.MaxLosRateRadps);
            Vec3d predictedLos = NormalizeOrZero(RotateAboutAxis(s.LosDirWorld, rate, dt));
            if (IsZero(predictedLos))
            {
                predictedLos = s.LosDirWorld;
            }

            Vec3d desiredBody = NormalizeOrZero(Rotate(qInv, predictedLos));
            Vec3d gateBody = SlewGimbalBody(priorGimbal, desiredBody, spec.MaxSlewRateRadps * dt, spec.GimbalLimitRad, out bool atLimit, out bool slewSaturated);
            bool coasting = s.Phase == IrSeekerPhase.Coasting;
            double coastElapsed = coasting ? s.CoastElapsedS + dt : 0.0;
            if (coasting && coastElapsed > MaxInertialCoastS)
            {
                return ResetTrackState(s) with
                {
                    Phase = IrSeekerPhase.Lost,
                    GimbalDirBody = gateBody,
                    BreakLockCount = s.BreakLockCount + 1,
                    CoastElapsedS = 0.0,
                    CoastTriggerCount = s.CoastTriggerCount,
                };
            }

            s = s with
            {
                GimbalDirBody = gateBody,
                LosDirWorld = predictedLos,
                LosRateWorldRadps = rate,
                TrackCentroidDirBody = NormalizeOrZero(Rotate(qInv, predictedLos)),
                LastCentroidErrorRd = default,
                LockTimeS = s.Phase == IrSeekerPhase.Locked ? s.LockTimeS + dt : s.LockTimeS,
                CoastElapsedS = coastElapsed,
                GimbalSlavingActive = coasting,
                GimbalAtLimit = atLimit,
                SlewSaturated = slewSaturated,
            };
            s = EnsurePublishedClosure(in spec, s, sensorVelocityMps, allowOptical: true);
            return s;
        }

        if (s.Phase == IrSeekerPhase.Searching || s.Phase == IrSeekerPhase.Lost)
        {
            s = s with
            {
                GimbalSlavingActive = false,
                CoastElapsedS = 0.0,
            };
        }

        return s;
    }

    private bool RenderFrame(
        in IrSeekerSpec spec,
        Gen4IirState prior,
        ReadOnlySpan<RadiantPrimitive> primitives,
        ReadOnlySpan<DircmBeam> dircmBeams,
        in OpticalEnvironment environment,
        Vec3d sensorPositionM,
        Vec3d sensorVelocityMps,
        Quatd q,
        Quatd qInv,
        double simTimeS,
        double dt,
        bool digitalHybridGnc,
        bool imuInsActive,
        out Gen4IirState next)
    {
        IirCapabilityFlags flags = spec.IirCapabilityFlags;
        bool localFilter = (flags & IirCapabilityFlags.LocalBackgroundFilter) != 0;
        bool agcEnabled = (flags & IirCapabilityFlags.AgcIntegrationControl) != 0;
        bool nccEnabled = (flags & IirCapabilityFlags.SilhouetteNcc) != 0;
        bool multiBlob = (flags & IirCapabilityFlags.MultiBlobPersistence) != 0;
        bool opticalTgo = (flags & IirCapabilityFlags.OpticalExpansionTgo) != 0;
        bool dualBand = (flags & IirCapabilityFlags.DualBandSpectralGate) != 0;
        _dualBandActive = dualBand;
        bool coastAllowed = IsCoastAuthorized(in spec, digitalHybridGnc, imuInsActive);

        Gen4IirState state = prior with
        {
            Initialized = true,
            FrameCount = prior.FrameCount + 1,
            Mode = IrSeekerMode.ImagingFpa,
            GimbalSlavingActive = false,
            CoastBySaturation = false,
            CoastByNcc = false,
        };
        double frameDt = prior.FrameCount == 0 || !(prior.LastFrameTimeS >= 0.0) || !(simTimeS > prior.LastFrameTimeS)
            ? dt
            : Math.Max(1e-6, simTimeS - prior.LastFrameTimeS);

        bool wasLocked = prior.Phase == IrSeekerPhase.Locked;
        bool wasCoasting = prior.Phase == IrSeekerPhase.Coasting;
        bool wasTracking = wasLocked || wasCoasting;

        if (wasCoasting && !coastAllowed)
        {
            state = ResetTrackState(state) with
            {
                Phase = IrSeekerPhase.Lost,
                TickCount = state.TickCount,
                BreakLockCount = state.BreakLockCount + 1,
            };
            wasLocked = false;
            wasCoasting = false;
            wasTracking = false;
        }

        Vec3d priorGimbal = IsZero(prior.GimbalDirBody) ? new Vec3d(1, 0, 0) : NormalizeOrZero(prior.GimbalDirBody);
        Vec3d predictedRate = ClampRate(prior.LosRateWorldRadps, spec.MaxLosRateRadps);
        Vec3d predictedLos = prior.LosDirWorld;
        Vec3d gateBody;
        bool preSlewAtLimit = false;
        bool preSlewSaturated = false;
        if (wasTracking && !IsZero(prior.LosDirWorld))
        {
            predictedLos = NormalizeOrZero(RotateAboutAxis(prior.LosDirWorld, predictedRate, dt));
            if (IsZero(predictedLos))
            {
                predictedLos = prior.LosDirWorld;
            }

            Vec3d desiredBody = NormalizeOrZero(Rotate(qInv, predictedLos));
            gateBody = SlewGimbalBody(priorGimbal, desiredBody, spec.MaxSlewRateRadps * dt, spec.GimbalLimitRad, out preSlewAtLimit, out preSlewSaturated);
        }
        else
        {
            gateBody = priorGimbal;
        }

        BuildGimbalBasis(gateBody, out Vec3d rightB, out Vec3d downB);
        double ifov = spec.IfovRad;
        double omega = ifov * ifov;

        // ---------------- Stage 1: coarse 4x4 background fill + bilinear upsample ----------------
        FillCoarseBackground(in spec, in environment, sensorPositionM, q, gateBody, rightB, downB, ifov, dualBand);
        BilinearUpsampleBackground(dualBand);

        // ---------------- Project in-FOV primitives and cluster range for path queries ----------------
        ProjectPrimitives(primitives, sensorPositionM, qInv, gateBody, rightB, downB, spec.FieldOfViewRad, ifov);
        EvaluatePrimitiveGroups(spec, in environment, sensorPositionM, primitives, dualBand);

        // ---------------- Stage 2: opaque solids, front-to-back (range, index) sorted ----------------
        // The projected list is sorted by (range, primitive index); draw opaque solids first and
        // additive emitters second so order is deterministic and independent of emitter ordering.
        for (int pass = 0; pass < 2; pass++)
        {
            bool additive = pass == 1;
            for (int k = 0; k < _projectedCount; k++)
            {
                int primIndex = _projected[k].PrimitiveIndex;
                if (primIndex < 0 || primitives[primIndex].IsOpaqueSolid == additive)
                {
                    continue;
                }

                DrawProjectedPrimitive(in spec, primitives, primIndex, k, additive, dualBand, omega);
            }
        }

        // ---------------- Stage 4: causal DIRCM & solar radial veiling glare ----------------
        _veilingGlarePeakWm2 = 0.0;
        _sunGlarePeakWm2 = 0.0;
        AddDircmVeilingGlare(in spec, dircmBeams, in environment, sensorPositionM, q, qInv, gateBody, rightB, downB, ifov, dualBand);
        AddSolarVeilingGlare(in spec, in environment, sensorPositionM, q, qInv, gateBody, rightB, downB, ifov, dualBand);

        // ---------------- Stage 5: separable PSF, BLIP/read noise, AGC, E_sat clamp ----------------
        BlurRadiance(_radBuf, _blurScratch);
        if (dualBand)
        {
            BlurRadiance(_spectralBuf, _blurScratch);
        }

        double peak = 0.0;
        for (int i = 0; i < PixelCount; i++)
        {
            double v = _radBuf[i];
            if (v > peak)
            {
                peak = v;
            }
        }

        double eSat = spec.SaturationIrradianceWm2;
        double agcGain = 1.0;
        bool agcActive = false;
        if (agcEnabled && peak > eSat)
        {
            agcGain = Math.Clamp(eSat * spec.AgcHeadroomRatio / peak, AgcMinimumGainLin, 1.0);
            agcActive = agcGain < 1.0;
        }

        ulong noise0 = state.NoiseState0;
        ulong noise1 = state.NoiseState1;
        if (!state.NoiseRngInitialized || (noise0 == 0UL && noise1 == 0UL))
        {
            SeedXoshiro(state.NoiseSeed, out noise0, out noise1);
        }

        int saturatedCount = 0;
        for (int i = 0; i < PixelCount; i++)
        {
            double signal = _radBuf[i] * agcGain;
            // Read noise is fixed in the output (post-AGC) domain: gain attenuates the signal
            // against NEI, so read-noise SNR falls by exactly agcGain (not agcGain^2).
            double sigma = Math.Sqrt((spec.NoiseEquivalentIrradianceWm2 * spec.NoiseEquivalentIrradianceWm2) +
                (spec.MwirBlipNoiseCoefficientWm2 * Math.Max(signal, 0.0)));
            double z = NextStandardNormal(ref noise0, ref noise1);
            double value = signal + (sigma * z);
            if (value >= eSat)
            {
                saturatedCount++;
                value = eSat;
            }
            else if (value < 0.0)
            {
                value = 0.0;
            }

            _radBuf[i] = (float)value;
        }

        if (dualBand)
        {
            // Derive a domain-separated local PRNG state for Band 2 without advancing Band 1's
            // (noise0, noise1) state, so toggling dualBand preserves bit-identical Band 1 noise.
            ulong specSeed = noise0 ^ (noise1 * 0x9E3779B97F4A7C15UL) ^ 0x517CC1B727220A95UL;
            SeedXoshiro(specSeed, out ulong specNoise0, out ulong specNoise1);
            for (int i = 0; i < PixelCount; i++)
            {
                double signal = _spectralBuf[i] * agcGain;
                double sigma = Math.Sqrt((spec.NoiseEquivalentIrradianceWm2 * spec.NoiseEquivalentIrradianceWm2) +
                    (spec.SwirBlipNoiseCoefficientWm2 * Math.Max(signal, 0.0)));
                double z = NextStandardNormal(ref specNoise0, ref specNoise1);
                double value = signal + (sigma * z);
                if (value >= eSat)
                {
                    value = eSat;
                }
                else if (value < 0.0)
                {
                    value = 0.0;
                }

                _spectralBuf[i] = (float)value;
            }
        }

        double satFraction = saturatedCount / (double)PixelCount;

        // ---------------- Stage 6a: optional local high-pass residual + robust threshold + CCL ----------------
        Span<float> frame = localFilter ? _residualBuf.AsSpan() : _radBuf.AsSpan();
        if (localFilter)
        {
            HighPass9x9(_radBuf, _residualBuf, _blurScratch);
        }

        Span<float> spectralFrame = dualBand ? (localFilter ? _spectralScratch.AsSpan() : _spectralBuf.AsSpan()) : default;
        if (dualBand && localFilter)
        {
            HighPass9x9(_spectralBuf, _spectralScratch, _blurScratch);
        }

        ComputeRobustStats(frame, out double median, out double sigmaFrame);
        _frameMedian = median;
        _frameSigma = sigmaFrame;
        double spectralMedian = 0.0;
        if (dualBand)
        {
            ComputeMedian(spectralFrame, out spectralMedian);
        }

        double positiveLevel = median + (ThresholdMads * sigmaFrame);
        double negativeLevel = median - (ThresholdMads * sigmaFrame);
        _frameThreshold = positiveLevel;
        ComputeMedian(_radBuf.AsSpan(), out double rawMedian);
        LabelBlobs(frame, spectralFrame, _radBuf.AsSpan(), rawMedian, localFilter, dualBand, median, spectralMedian, positiveLevel, negativeLevel, sigmaFrame);

        // ---------------- Stage 6b: tracker selection, NCC, coast, optical t_go ----------------
        double predU = 31.5;
        double predV = 31.5;
        bool predValid = false;
        if (wasTracking && !IsZero(predictedLos))
        {
            ProjectWorldDirection(predictedLos, qInv, gateBody, rightB, downB, ifov, out predU, out predV, out predValid);
        }

        bool tone = false;
        bool nccEvaluatedFrame = false;
        bool nccBreakFrame = false;
        bool saturationBreakFrame = satFraction > SaturationBreakFraction;
        bool coastBySatFrame = false;
        bool coastByNccFrame = false;

        IirBlobTrackSlots tracks = state.Tracks;
        int targetTrackIndex = state.TargetTrackIndex;
        // Update point tracks on every frame in which the flag is enabled; tracks are a pure
        // function of the CCL point blobs, so doing it unconditionally keeps the 8-slot store current.
        if (multiBlob)
        {
            UpdatePointTracks(ref tracks, frameDt, out int updatedTargetTrack, priorTargetTrackIndex: state.TargetTrackIndex, preferExistingTarget: wasTracking && wasLocked && state.LastDiameterPx < ResolvedDiameterPx);
            if (wasTracking && wasLocked && state.LastDiameterPx < ResolvedDiameterPx && updatedTargetTrack >= 0)
            {
                targetTrackIndex = updatedTargetTrack;
            }
            else if (!wasTracking)
            {
                targetTrackIndex = updatedTargetTrack;
            }
        }

        bool chosen = false;
        IirBlob select = default;
        bool chosenResolved = false;
        double chosenNcc = 0.0;
        bool chosenNccEvaluated = false;
        bool templateNewlyCreated = false;
        double selectSnr = 0.0;

        if (wasCoasting)
        {
            if (satFraction > SaturationBreakFraction)
            {
                state = ContinueCoast(in spec, state, sensorVelocityMps, gateBody, qInv, dt, preSlewAtLimit, preSlewSaturated, out tone);
                state = state with
                {
                    Tracks = tracks,
                    TargetTrackIndex = targetTrackIndex,
                    SaturationFraction = satFraction,
                    AgcGain = agcGain,
                    FramePeakFluxWm2 = peak,
                    LastFrameTimeS = simTimeS,
                    FrameDtS = frameDt,
                    NoiseState0 = noise0,
                    NoiseState1 = noise1,
                    NoiseRngInitialized = true,
                };
                _frameDiag = MakeFrameDiag(satFraction, agcGain, agcActive, peak, _blobCount, saturationBreakFrame: true, nccEvaluatedFrame, nccBreakFrame, coastBySatFrame, coastByNccFrame);
                next = state;
                return true;
            }

            bool reacquired = TrySelectTrackedCandidate(in spec, frame, spectralFrame, dualBand, nccEnabled, multiBlob, wasTracking, wasCoasting, prior.CoastElapsedS + dt, predU, predV, predValid, prior, tracks, targetTrackIndex,
                out select, out chosenResolved, out int blobIndex, out double nccVal, out bool nccEval, out bool templateInit, out double snrVal);
            if (reacquired && chosenResolved && nccEnabled && prior.TemplateValid && nccEval && nccVal < spec.NccBreakThreshold)
            {
                reacquired = false;
            }

            if (reacquired)
            {
                chosen = true;
                chosenNcc = nccVal;
                chosenNccEvaluated = nccEval;
                templateNewlyCreated = templateInit;
                selectSnr = snrVal;
                state = state with { SaturationFraction = satFraction, AgcGain = agcGain, FramePeakFluxWm2 = peak, NoiseState0 = noise0, NoiseState1 = noise1, NoiseRngInitialized = true };
                state = state with { Phase = IrSeekerPhase.Locked, InertialCoastActive = false, CoastBySaturation = false, CoastByNcc = false, CoastElapsedS = 0.0, CoastClearFrames = 0, GimbalSlavingActive = false };
                // Continue into the common locked update below.
            }
            else
            {
                uint clearFrames = state.CoastClearFrames + 1;
                if (clearFrames > 6)
                {
                    state = ResetTrackState(state) with
                    {
                        Phase = IrSeekerPhase.Lost,
                        TickCount = state.TickCount,
                        BreakLockCount = state.BreakLockCount + 1,
                        Tracks = tracks,
                        TargetTrackIndex = targetTrackIndex,
                        SaturationFraction = satFraction,
                        AgcGain = agcGain,
                        FramePeakFluxWm2 = peak,
                        LastFrameTimeS = simTimeS,
                        FrameDtS = frameDt,
                        NoiseState0 = noise0,
                        NoiseState1 = noise1,
                        NoiseRngInitialized = true,
                    };
                    _frameDiag = MakeFrameDiag(satFraction, agcGain, agcActive, peak, _blobCount, saturationBreakFrame: false, nccEval, nccBreakFrame: false, coastBySatFrame, coastByNccFrame);
                    next = state;
                    return true;
                }

                state = ContinueCoast(in spec, state, sensorVelocityMps, gateBody, qInv, dt, preSlewAtLimit, preSlewSaturated, out tone);
                state = state with
                {
                    CoastClearFrames = clearFrames,
                    Tracks = tracks,
                    TargetTrackIndex = targetTrackIndex,
                    SaturationFraction = satFraction,
                    AgcGain = agcGain,
                    FramePeakFluxWm2 = peak,
                    LastFrameTimeS = simTimeS,
                    FrameDtS = frameDt,
                    NoiseState0 = noise0,
                    NoiseState1 = noise1,
                    NoiseRngInitialized = true,
                };
                _frameDiag = MakeFrameDiag(satFraction, agcGain, agcActive, peak, _blobCount, saturationBreakFrame: false, nccEval, nccBreakFrame: false, coastBySatFrame, coastByNccFrame);
                next = state;
                return true;
            }
        }

        if (!chosen && wasLocked)
        {
            // Saturation always wins on a locked frame (live coast if authorized, else immediate break).
            if (saturationBreakFrame)
            {
                if (coastAllowed)
                {
                    coastBySatFrame = true;
                    state = EnterCoast(in spec, state, predictedLos, predictedRate, gateBody, qInv, sensorVelocityMps, simTimeS, bySaturation: true, byNcc: false, prior.OpticalTgoValid && opticalTgo);
                    state = state with
                    {
                        Tracks = tracks,
                        TargetTrackIndex = targetTrackIndex,
                        SaturationFraction = satFraction,
                        AgcGain = agcGain,
                        FramePeakFluxWm2 = peak,
                        LastFrameTimeS = simTimeS,
                        FrameDtS = frameDt,
                        NoiseState0 = noise0,
                        NoiseState1 = noise1,
                        NoiseRngInitialized = true,
                    };
                    _frameDiag = MakeFrameDiag(satFraction, agcGain, agcActive, peak, _blobCount, saturationBreakFrame: true, nccEvaluatedFrame: false, nccBreakFrame: false, coastBySaturation: true, coastByNcc: false);
                    next = state;
                    return true;
                }

                state = BreakLock(state, tracks, targetTrackIndex, satFraction, agcGain, peak, simTimeS, frameDt, noise0, noise1);
                _frameDiag = MakeFrameDiag(satFraction, agcGain, agcActive, peak, _blobCount, saturationBreakFrame: true, nccEvaluatedFrame: false, nccBreakFrame: false, coastBySaturation: false, coastByNcc: false);
                next = state;
                return true;
            }

            bool selected = TrySelectTrackedCandidate(in spec, frame, spectralFrame, dualBand, nccEnabled, multiBlob, wasTracking: true, wasCoasting: false, coastElapsedS: 0.0, predU, predV, predValid, prior, tracks, targetTrackIndex,
                out select, out chosenResolved, out int blobIndex, out double nccVal, out bool nccEval, out bool templateInit, out double snrVal);
            chosen = selected;
            chosenNcc = nccVal;
            chosenNccEvaluated = nccEval;
            templateNewlyCreated = templateInit;
            selectSnr = snrVal;
            nccEvaluatedFrame = nccEval;
            bool lowNcc = chosen && chosenResolved && nccEnabled && nccEval && chosenNcc < spec.NccBreakThreshold;
            nccBreakFrame = lowNcc;
            if (!chosen || lowNcc)
            {
                if (lowNcc && coastAllowed)
                {
                    coastByNccFrame = true;
                    state = EnterCoast(in spec, state, predictedLos, predictedRate, gateBody, qInv, sensorVelocityMps, simTimeS, bySaturation: false, byNcc: true, prior.OpticalTgoValid && opticalTgo);
                    state = state with
                    {
                        Tracks = tracks,
                        TargetTrackIndex = targetTrackIndex,
                        LastNcc = chosenNcc,
                        NccEvaluated = true,
                        SaturationFraction = satFraction,
                        AgcGain = agcGain,
                        FramePeakFluxWm2 = peak,
                        LastFrameTimeS = simTimeS,
                        FrameDtS = frameDt,
                        NoiseState0 = noise0,
                        NoiseState1 = noise1,
                        NoiseRngInitialized = true,
                    };
                    _frameDiag = MakeFrameDiag(satFraction, agcGain, agcActive, peak, _blobCount, saturationBreakFrame: false, nccEvaluatedFrame: true, nccBreakFrame: true, coastBySaturation: false, coastByNcc: true);
                    next = state;
                    return true;
                }

                if (!chosen && !lowNcc && state.BlobMissFrames < 2)
                {
                    // Short SNR fade: keep the inertial prediction and gimbal pointed along it
                    // for at most two consecutive frames before declaring break-lock. This is
                    // not an IRCCM coast (the track stays Locked and no CoastTriggerCount is
                    // consumed), and saturation/NCC breaks above bypass this tolerance.
                    uint misses = state.BlobMissFrames + 1;
                    state = state with
                    {
                        LosDirWorld = predictedLos,
                        LosRateWorldRadps = ClampRate(predictedRate, spec.MaxLosRateRadps),
                        TrackCentroidDirBody = NormalizeOrZero(Rotate(qInv, predictedLos)),
                        LockTimeS = state.LockTimeS + dt,
                        BlobMissFrames = misses,
                        Tracks = tracks,
                        TargetTrackIndex = targetTrackIndex,
                        SaturationFraction = satFraction,
                        AgcGain = agcGain,
                        FramePeakFluxWm2 = peak,
                        LastFrameTimeS = simTimeS,
                        FrameDtS = frameDt,
                        NoiseState0 = noise0,
                        NoiseState1 = noise1,
                        NoiseRngInitialized = true,
                        GimbalDirBody = gateBody,
                        LastNcc = nccEval ? chosenNcc : state.LastNcc,
                        NccEvaluated = nccEval,
                    };
                    _frameDiag = MakeFrameDiag(satFraction, agcGain, agcActive, peak, _blobCount, saturationBreakFrame: false, nccEvaluatedFrame: nccEval, nccBreakFrame: false, coastBySaturation: false, coastByNcc: false);
                    next = state;
                    return true;
                }

                state = BreakLock(state, tracks, targetTrackIndex, satFraction, agcGain, peak, simTimeS, frameDt, noise0, noise1);
                state = state with { LastNcc = nccEval ? chosenNcc : state.LastNcc, NccEvaluated = nccEval };
                _frameDiag = MakeFrameDiag(satFraction, agcGain, agcActive, peak, _blobCount, saturationBreakFrame: false, nccEvaluatedFrame: nccEval, nccBreakFrame: lowNcc, coastBySaturation: false, coastByNcc: false);
                next = state;
                return true;
            }

        }
        else if (!chosen && !wasCoasting && !wasLocked)
        {
            // Searching or Lost: acquire the strongest blob passing the acquisition SNR threshold.
            int best = -1;
            double bestFlux = -1.0;
            for (int b = 0; b < _blobCount; b++)
            {
                IirBlob blob = _blobs[b];
                if (blob.Area <= 0 || !(blob.Magnitude > 0.0f) || blob.IsRingingHalo)
                {
                    continue;
                }

                if (dualBand && !SpectralCompatible(in spec, prior, blob))
                {
                    continue;
                }

                double snr = BlobSnr(blob, sigmaFrame);
                if (snr < spec.AcquisitionSnrThreshold)
                {
                    continue;
                }

                if (blob.Magnitude > bestFlux)
                {
                    bestFlux = blob.Magnitude;
                    best = b;
                }
            }

            if (best >= 0)
            {
                select = _blobs[best];
                chosenResolved = select.DiameterPx >= ResolvedDiameterPx;
                selectSnr = BlobSnr(select, sigmaFrame);
                templateNewlyCreated = false;
                uint hits = 1;
                if (state.TentativeValid && Distance(select.U, select.V, state.TentativeU, state.TentativeV) <= PointTrackGatePx)
                {
                    hits = state.TentativeHits + 1;
                }

                if (hits < 3)
                {
                    state = state with
                    {
                        Phase = IrSeekerPhase.Searching,
                        GimbalDirBody = gateBody,
                        TentativeValid = true,
                        TentativeU = select.U,
                        TentativeV = select.V,
                        TentativeHits = hits,
                        Tracks = tracks,
                        TargetTrackIndex = multiBlob ? targetTrackIndex : -1,
                        SaturationFraction = satFraction,
                        AgcGain = agcGain,
                        FramePeakFluxWm2 = peak,
                        LastFrameTimeS = simTimeS,
                        FrameDtS = frameDt,
                        NoiseState0 = noise0,
                        NoiseState1 = noise1,
                        NoiseRngInitialized = true,
                        InertialCoastActive = false,
                        CoastElapsedS = 0.0,
                        GimbalSlavingActive = false,
                    };
                    _frameDiag = MakeFrameDiag(satFraction, agcGain, agcActive, peak, _blobCount, saturationBreakFrame, nccEvaluatedFrame, nccBreakFrame, coastBySatFrame, coastByNccFrame);
                    next = state;
                    return true;
                }

                chosen = true;
                if (multiBlob && !chosenResolved)
                {
                    int slot = _blobTrackSlot[best];
                    targetTrackIndex = slot >= 0 ? slot : -1;
                }
                else
                {
                    targetTrackIndex = -1;
                }
            }
        }

        if (chosen && (wasLocked || wasCoasting || !wasTracking))
        {
            // Common accepted-lock update: centroid LOS, angular rate, template adaptation, t_go.
            Vec3d centroidWorld = PixelToWorldDirection(select.U, select.V, gateBody, rightB, downB, q, ifov);
            Vec3d centroidBody = NormalizeOrZero(Rotate(qInv, centroidWorld));
            Vec3d rate = wasTracking ? ClampRate(prior.LosRateWorldRadps, spec.MaxLosRateRadps) : default;
            if (wasTracking && frameDt > 0.0 && !IsZero(prior.LosDirWorld))
            {
                // predictedLos is the prior rendered LOS advanced to this frame across every
                // elapsed tick (including cadence skips). The residual is therefore the rendered-
                // frame centroid innovation; divide it by frameDt (period*dt under skipping), not
                // one simulation tick, before applying the 0.30 rate gain. This is the alpha-beta
                // equivalent of 0.70*priorRate + 0.30*measuredRate without the period-dependent
                // overshoot/unstable gain of a single-tick divisor.
                Vec3d du = Scale(Sub(centroidWorld, predictedLos), 1.0 / frameDt);
                Vec3d measured = Cross(centroidWorld, du);
                rate = ClampRate(Add(rate, Scale(measured, 0.30)), spec.MaxLosRateRadps);
            }

            Vec3d newGimbal;
            bool gimbalLimitFlag;
            bool slewSatFlag;
            // The pre-frame tracking slew already consumed part of this tick's single rate budget.
            // Spend only the remainder on the measurement recenter so the total gimbal motion
            // from priorGimbal to newGimbal never exceeds MaxSlewRateRadps * dt.
            double maxSlewStep = spec.MaxSlewRateRadps * dt;
            double preSlewUsed = wasTracking ? Math.Min(maxSlewStep, AngleBetween(priorGimbal, gateBody)) : 0.0;
            double residualSlewStep = Math.Max(0.0, maxSlewStep - preSlewUsed);
            newGimbal = SlewGimbalBody(gateBody, centroidBody, residualSlewStep, spec.GimbalLimitRad, out gimbalLimitFlag, out slewSatFlag);
            gimbalLimitFlag |= preSlewAtLimit;
            slewSatFlag |= preSlewSaturated;

            double errPx = Math.Sqrt(((select.U - predU) * (select.U - predU)) + ((select.V - predV) * (select.V - predV)));
            double pixelVelU = 0.0;
            double pixelVelV = 0.0;
            if (wasTracking && state.HasPixelReference && frameDt > 0.0)
            {
                pixelVelU = (select.U - state.LastCentroidU) / frameDt;
                pixelVelV = (select.V - state.LastCentroidV) / frameDt;
            }

            IirTemplate9x9 template = state.Template;
            bool templateValid = state.TemplateValid;
            double ncc = chosenNcc;
            bool nccEvaluated = chosenNccEvaluated;
            if (chosenResolved && nccEnabled)
            {
                double patchStep = NccSamplingStepPx(in select, localFilter);
                LastNccStepPx = patchStep;
                if (!templateValid)
                {
                    ExtractNormalizedPatch(_radBuf, select.U, select.V, patchStep, _patch);
                    template = default;
                    for (int i = 0; i < 81; i++)
                    {
                        template[i] = _patch[i];
                    }

                    templateValid = true;
                    ncc = 1.0;
                    nccEvaluated = true;
                    templateNewlyCreated = true;
                }
                else if (!nccEvaluated)
                {
                    ncc = EvaluateNcc(in template, _radBuf, select.U, select.V, patchStep);
                    nccEvaluated = true;
                }

                // Freeze continuous template adaptation (alpha = 0) when coasting or during
                // competing non-ringing decoy / spectral / brightness / saturation transients
                // inside the 9x9 NCC template window. Unresolved blobs are already excluded by
                // chosenResolved (DiameterPx >= ResolvedDiameterPx). Dimmer spectrally compatible
                // airframe sub-blobs do not freeze scale adaptation at close range.
                double adaptClearancePx = Math.Max(4.0, Math.Max(4.0 * patchStep, select.DiameterPx));
                bool hasCompetingDecoy = false;
                for (int bi = 0; bi < _blobCount; bi++)
                {
                    IirBlob b = _blobs[bi];
                    if (b.IsRingingHalo || b.Area <= 0 || !(b.Magnitude > 0.0f))
                    {
                        continue;
                    }

                    // Skip the selected blob itself.
                    if (b.U == select.U && b.V == select.V && b.Area == select.Area && b.Magnitude == select.Magnitude)
                    {
                        continue;
                    }

                    if (Distance(b.U, b.V, select.U, select.V) > adaptClearancePx)
                    {
                        continue;
                    }

                    bool competingFlux = b.Magnitude >= (0.25f * select.Magnitude);
                    bool spectralDecoy = dualBand && !SpectralCompatible(in spec, prior, b);
                    if (competingFlux || spectralDecoy)
                    {
                        hasCompetingDecoy = true;
                        break;
                    }
                }

                bool cleanSingleBlob = !hasCompetingDecoy;
                bool spectralClean = !dualBand || SpectralCompatible(in spec, prior, select);
                if (!templateNewlyCreated &&
                    !wasCoasting &&
                    !coastBySatFrame &&
                    !coastByNccFrame &&
                    cleanSingleBlob &&
                    spectralClean &&
                    ncc > TemplateAdaptMinNcc &&
                    satFraction < TemplateAdaptMaxSaturation &&
                    !BrightnessJump(select.Magnitude, state.LastFluxMagnitude))
                {
                    if (ExtractNormalizedPatch(_radBuf, select.U, select.V, patchStep, _patch))
                    {
                        double alpha = spec.NccAdaptAlpha;
                        double normSq = 0.0;
                        for (int i = 0; i < 81; i++)
                        {
                            double v = ((1.0 - alpha) * template[i]) + (alpha * _patch[i]);
                            template[i] = (float)v;
                            normSq += v * v;
                        }

                        if (normSq > 1e-20)
                        {
                            double inv = 1.0 / Math.Sqrt(normSq);
                            for (int i = 0; i < 81; i++)
                            {
                                template[i] = (float)(template[i] * inv);
                            }
                        }
                    }
                }
            }
            else if (!chosenResolved)
            {
                nccEvaluated = false;
                ncc = 0.0;
            }

            if (wasCoasting)
            {
                state = state with { InertialCoastActive = false, CoastBySaturation = false, CoastByNcc = false, CoastElapsedS = 0.0, CoastClearFrames = 0 };
            }

            double diameterPx = select.DiameterPx;
            bool resolved = chosenResolved;
            // Optical angular diameter from the raw-radiance flux second moment around the
            // tracked blob (PSF variance removed). Thresholded blob area is intentionally NOT
            // used for theta: ringing lobes make it saturate/sub-pixel-pop, which would corrupt
            // theta_dot and t_go even though it is fine for the resolved/point regime gate.
            double opticalDiameterPx = select.RawMomentR2 > 1.0
                ? 2.0 * Math.Sqrt(2.0 * (select.RawMomentR2 - 1.0))
                : 0.0;
            if (!double.IsFinite(opticalDiameterPx) || opticalDiameterPx > N)
            {
                opticalDiameterPx = Math.Min(N, double.IsFinite(opticalDiameterPx) ? opticalDiameterPx : 0.0);
            }

            double theta = opticalDiameterPx * ifov;
            double thetaFiltered;
            double thetaRate;
            bool thetaInit;
            double tgo = 0.0;
            bool tgoValid = false;
            if (resolved && opticalTgo && !coastBySatFrame && !coastByNccFrame)
            {
                if (state.ThetaFilterInitialized && state.ResolvedRegime && frameDt > 0.0)
                {
                    const double thetaTauS = 0.12;
                    double alphaT = Math.Clamp(frameDt / (thetaTauS + frameDt), 0.01, 0.9);
                    thetaFiltered = state.ThetaFilteredRad + (alphaT * (theta - state.ThetaFilteredRad));
                    double rawRate = (thetaFiltered - state.ThetaFilteredRad) / frameDt;
                    thetaRate = rawRate;
                    thetaInit = true;
                    if (thetaRate > 1e-9 && opticalDiameterPx >= OpticalExpansionMinDiameterPx)
                    {
                        // thetaFiltered lags theta by ~thetaTauS; for theta ~ 1/R the lagged
                        // ratio theta/theta_dot overestimates t_go by that lag, which is removed.
                        tgo = Math.Clamp((thetaFiltered / thetaRate) - thetaTauS, MinTgoS, MaxTgoS);
                        tgoValid = true;
                    }
                }
                else if (state.ThetaFilterInitialized && state.ResolvedRegime)
                {
                    // dt == 0: no time elapsed, so hold the filtered angular size/rate and any
                    // valid optical t_go instead of dividing by zero.
                    const double thetaTauS = 0.12;
                    thetaFiltered = state.ThetaFilteredRad;
                    thetaRate = state.ThetaRateFilteredRadps;
                    thetaInit = true;
                    if (thetaRate > 1e-9 && opticalDiameterPx >= OpticalExpansionMinDiameterPx)
                    {
                        tgo = Math.Clamp((thetaFiltered / thetaRate) - thetaTauS, MinTgoS, MaxTgoS);
                        tgoValid = true;
                    }
                }
                else
                {
                    thetaFiltered = theta;
                    thetaRate = 0.0;
                    thetaInit = true;
                }
            }
            else
            {
                thetaFiltered = resolved ? theta : 0.0;
                thetaRate = 0.0;
                thetaInit = resolved && opticalTgo;
            }

            double spectralRatio = select.SpectralRatioValid ? select.SpectralRatio : 0.0;
            bool spectralRefValid = state.HasSpectralReference;
            double spectralRef = state.SpectralReferenceRatio;
            if (dualBand && select.SpectralRatioValid)
            {
                if (!spectralRefValid)
                {
                    spectralRef = spectralRatio;
                    spectralRefValid = true;
                }
                else if (wasLocked && select.SpectralRatio > 0.0 && spectralRef > 0.0)
                {
                    spectralRef = AdaptSpectralReference(in spec, spectralRef, spectralRatio);
                }
            }

            Gen4IirState accepted = ResetTrackState(state) with
            {
                Phase = IrSeekerPhase.Locked,
                TickCount = state.TickCount,
                Mode = IrSeekerMode.ImagingFpa,
                GimbalDirBody = newGimbal,
                LosDirWorld = centroidWorld,
                LosRateWorldRadps = rate,
                TrackCentroidDirBody = centroidBody,
                LastCentroidErrorRd = new Vec3d((select.U - predU) * ifov, (select.V - predV) * ifov, 0.0),
                TrackSnr = selectSnr,
                // Polarity memory follows the dominant peak sign (high-pass ring lobes can
                // make the signed sum cancel or flip); magnitude is the robust total energy.
                TrackFluxWm2 = select.Polarity * (double)select.Magnitude,
                LastFluxMagnitude = select.Magnitude,
                LockTimeS = (wasTracking ? state.LockTimeS : 0.0) + dt,
                CoastTriggerCount = state.CoastTriggerCount,
                BreakLockCount = state.BreakLockCount,
                Tracks = tracks,
                TargetTrackIndex = targetTrackIndex,
                HasPixelReference = true,
                LastCentroidU = select.U,
                LastCentroidV = select.V,
                PixelVelU = pixelVelU,
                PixelVelV = pixelVelV,
                LastCentroidErrorPx = errPx,
                LastDiameterPx = diameterPx,
                ResolvedRegime = resolved,
                Template = template,
                TemplateValid = templateValid,
                LastNcc = ncc,
                NccEvaluated = nccEvaluated,
                SaturationFraction = satFraction,
                AgcGain = agcGain,
                FramePeakFluxWm2 = peak,
                LastFrameTimeS = simTimeS,
                FrameDtS = frameDt,
                NoiseState0 = noise0,
                NoiseState1 = noise1,
                NoiseRngInitialized = true,
                LastThetaRad = theta,
                ThetaFilteredRad = thetaFiltered,
                ThetaRateFilteredRadps = thetaRate,
                ThetaFilterInitialized = thetaInit,
                OpticalTgoS = tgo,
                OpticalTgoValid = tgoValid,
                InertialCoastActive = false,
                CoastBySaturation = false,
                CoastByNcc = false,
                CoastElapsedS = 0.0,
                CoastClearFrames = 0,
                GimbalSlavingActive = false,
                GimbalAtLimit = gimbalLimitFlag,
                SlewSaturated = slewSatFlag,
                HasSpectralReference = spectralRefValid,
                SpectralReferenceRatio = spectralRef,
                LastSpectralRatio = spectralRatio,
                PublishedClosingSpeedMps = 0.0,
                PublishedClosingSource = ClosingSpeedSource.NominalConstant,
            };
            accepted = EnsurePublishedClosure(in spec, accepted, sensorVelocityMps, allowOptical: opticalTgo);
            state = accepted;
            tone = true;
            _frameDiag = MakeFrameDiag(satFraction, agcGain, agcActive, peak, _blobCount, saturationBreakFrame: false, nccEvaluatedFrame: nccEvaluated, nccBreakFrame: false, coastBySaturation: false, coastByNcc: false);
        }
        else if (!chosen)
        {
            // Searching with no acceptable blob: keep searching, caged on prior gimbal.
            state = state with
            {
                Phase = IrSeekerPhase.Searching,
                GimbalDirBody = gateBody,
                TentativeValid = false,
                TentativeU = 0f,
                TentativeV = 0f,
                TentativeHits = 0,
                Tracks = tracks,
                TargetTrackIndex = multiBlob ? targetTrackIndex : -1,
                SaturationFraction = satFraction,
                AgcGain = agcGain,
                FramePeakFluxWm2 = peak,
                LastFrameTimeS = simTimeS,
                FrameDtS = frameDt,
                NoiseState0 = noise0,
                NoiseState1 = noise1,
                NoiseRngInitialized = true,
                InertialCoastActive = false,
                CoastElapsedS = 0.0,
                GimbalSlavingActive = false,
                LastNcc = nccEvaluatedFrame ? chosenNcc : 0.0,
                NccEvaluated = nccEvaluatedFrame,
            };
            state = EnsurePublishedClosure(in spec, state, sensorVelocityMps, allowOptical: false);
            _frameDiag = MakeFrameDiag(satFraction, agcGain, agcActive, peak, _blobCount, saturationBreakFrame, nccEvaluatedFrame, nccBreakFrame, coastBySatFrame, coastByNccFrame);
        }

        if (!chosen && !wasLocked && !wasCoasting && prior.Phase != IrSeekerPhase.Lost && prior.Phase != IrSeekerPhase.Searching)
        {
            state = state with { Phase = IrSeekerPhase.Searching };
        }

        next = state;
        return true;
    }

    private static Gen4IirState ContinueCoast(
        in IrSeekerSpec spec,
        Gen4IirState state,
        Vec3d sensorVelocityMps,
        Vec3d gateBody,
        Quatd qInv,
        double dt,
        bool atLimit,
        bool slewSaturated,
        out bool tone)
    {
        double elapsed = state.CoastElapsedS + dt;
        if (elapsed > MaxInertialCoastS)
        {
            Gen4IirState lost = ResetTrackState(state) with
            {
                Phase = IrSeekerPhase.Lost,
                TickCount = state.TickCount,
                BreakLockCount = state.BreakLockCount + 1,
                CoastElapsedS = 0.0,
                GimbalSlavingActive = false,
            };
            tone = false;
            return lost;
        }

        // Live INS propagation on rendered coast frames: advance the held inertial LOS and its
        // angular rate by the frame interval and slave the gimbal/correlation gate to it.
        Vec3d rate = ClampRate(state.LosRateWorldRadps, spec.MaxLosRateRadps);
        Vec3d propagatedLos = NormalizeOrZero(RotateAboutAxis(state.LosDirWorld, rate, dt));
        if (IsZero(propagatedLos))
        {
            propagatedLos = state.LosDirWorld;
        }

        Gen4IirState next = state with
        {
            Phase = IrSeekerPhase.Coasting,
            InertialCoastActive = true,
            CoastElapsedS = elapsed,
            GimbalDirBody = gateBody,
            LosDirWorld = propagatedLos,
            LosRateWorldRadps = rate,
            TrackCentroidDirBody = NormalizeOrZero(Rotate(qInv, propagatedLos)),
            GimbalSlavingActive = true,
            GimbalAtLimit = atLimit,
            SlewSaturated = slewSaturated,
        };
        next = EnsurePublishedClosure(in spec, next, sensorVelocityMps, allowOptical: (spec.IirCapabilityFlags & IirCapabilityFlags.OpticalExpansionTgo) != 0);
        tone = true;
        return next;
    }

    private static Gen4IirState EnterCoast(
        in IrSeekerSpec spec,
        Gen4IirState state,
        Vec3d losWorld,
        Vec3d rateWorld,
        Vec3d gateBody,
        Quatd qInv,
        Vec3d sensorVelocityMps,
        double simTimeS,
        bool bySaturation,
        bool byNcc,
        bool keepOpticalTgo)
    {
        Gen4IirState next = state with
        {
            Phase = IrSeekerPhase.Coasting,
            InertialCoastActive = true,
            CoastBySaturation = bySaturation,
            CoastByNcc = byNcc,
            CoastElapsedS = 0.0,
            CoastStartTimeS = simTimeS,
            CoastClearFrames = 0,
            BlobMissFrames = 0,
            TentativeValid = false,
            TentativeU = 0f,
            TentativeV = 0f,
            TentativeHits = 0,
            GimbalDirBody = gateBody,
            LosDirWorld = losWorld,
            LosRateWorldRadps = ClampRate(rateWorld, spec.MaxLosRateRadps),
            TrackCentroidDirBody = NormalizeOrZero(Rotate(qInv, losWorld)),
            GimbalSlavingActive = true,
            CoastTriggerCount = state.CoastTriggerCount + 1,
            OpticalTgoValid = keepOpticalTgo && state.OpticalTgoValid,
            OpticalTgoS = keepOpticalTgo && state.OpticalTgoValid ? state.OpticalTgoS : 0.0,
        };
        return EnsurePublishedClosure(in spec, next, sensorVelocityMps, allowOptical: keepOpticalTgo);
    }

    private static Gen4IirState BreakLock(
        Gen4IirState state,
        IirBlobTrackSlots tracks,
        int targetTrackIndex,
        double satFraction,
        double agcGain,
        double peak,
        double simTimeS,
        double frameDt,
        ulong noise0,
        ulong noise1)
    {
        return ResetTrackState(state) with
        {
            Phase = IrSeekerPhase.Lost,
            TickCount = state.TickCount,
            BreakLockCount = state.BreakLockCount + 1,
            CoastTriggerCount = state.CoastTriggerCount,
            Tracks = tracks,
            TargetTrackIndex = targetTrackIndex,
            SaturationFraction = satFraction,
            AgcGain = agcGain,
            FramePeakFluxWm2 = peak,
            LastFrameTimeS = simTimeS,
            FrameDtS = frameDt,
            NoiseState0 = noise0,
            NoiseState1 = noise1,
            NoiseRngInitialized = true,
            GimbalSlavingActive = false,
        };
    }

    private static Gen4IirState EnsurePublishedClosure(in IrSeekerSpec spec, Gen4IirState state, Vec3d sensorVelocityMps, bool allowOptical)
    {
        bool opticalTgo = allowOptical && (spec.IirCapabilityFlags & IirCapabilityFlags.OpticalExpansionTgo) != 0 && state.OpticalTgoValid && state.OpticalTgoS > 0.0;
        if (opticalTgo)
        {
            double closing = Dot(sensorVelocityMps, state.LosDirWorld);
            if (!double.IsFinite(closing) || closing < 0.0)
            {
                closing = 0.0;
            }

            return state with
            {
                PublishedClosingSpeedMps = closing,
                PublishedClosingSource = ClosingSpeedSource.InsOrOpticalExpansion,
            };
        }

        return state with
        {
            PublishedClosingSpeedMps = 0.0,
            PublishedClosingSource = ClosingSpeedSource.NominalConstant,
        };
    }

    private static double BlobSnr(IirBlob blob, double sigma)
    {
        double s = Math.Max(sigma, 1e-18);
        double snr = blob.Magnitude / (s * Math.Sqrt(Math.Max(1, blob.Area)));
        return double.IsFinite(snr) ? snr : 0.0;
    }

    private bool TrySelectTrackedCandidate(
        in IrSeekerSpec spec,
        ReadOnlySpan<float> frame,
        ReadOnlySpan<float> spectralFrame,
        bool dualBand,
        bool nccEnabled,
        bool multiBlob,
        bool wasTracking,
        bool wasCoasting,
        double coastElapsedS,
        double predU,
        double predV,
        bool predValid,
        Gen4IirState prior,
        IirBlobTrackSlots tracks,
        int targetTrackIndex,
        out IirBlob selected,
        out bool selectedResolved,
        out int selectedIndex,
        out double nccValue,
        out bool nccEvaluated,
        out bool templateInit,
        out double snrValue)
    {
        selected = default;
        selectedResolved = false;
        selectedIndex = -1;
        nccValue = 0.0;
        nccEvaluated = false;
        templateInit = false;
        snrValue = 0.0;
        double sigma = EstimateNoiseSigma(frame);
        bool localFilter = (spec.IirCapabilityFlags & IirCapabilityFlags.LocalBackgroundFilter) != 0;
        double gateRadius = CoastReacquisitionGateRadiusPx(in spec, wasCoasting, coastElapsedS);
        IirTemplate9x9 priorTemplate = prior.Template;
        bool hasPriorPolarity = wasTracking && prior.TrackFluxWm2 != 0.0;
        double priorSign = prior.TrackFluxWm2 >= 0.0 ? 1.0 : -1.0;

        // At least one blob must lie inside the kinematic gate before any association runs.
        bool anyGated = false;
        for (int b = 0; b < _blobCount; b++)
        {
            if (IsGatedCandidate(_blobs[b], hasPriorPolarity, priorSign, predU, predV, predValid, gateRadius))
            {
                anyGated = true;
                break;
            }
        }

        if (!anyGated)
        {
            return false;
        }

        bool useMulti = multiBlob && prior.LastDiameterPx < ResolvedDiameterPx && wasTracking;
        int preferred = -1;
        if (useMulti && targetTrackIndex >= 0 && targetTrackIndex < MaxPointTracks)
        {
            preferred = _trackBlob[targetTrackIndex];
            if (preferred >= 0)
            {
                IirBlob tb = _blobs[preferred];
                double preferredGateRadius = wasCoasting ? gateRadius : PointTrackGatePx;
                if (!IsGatedCandidate(tb, hasPriorPolarity, priorSign, predU, predV, predValid, preferredGateRadius) ||
                    tb.DiameterPx >= ResolvedDiameterPx)
                {
                    preferred = -1;
                }
            }
        }

        // Resolved NCC candidates: evaluate only at CCL blob centroids inside the kinematic gate.
        int bestNccIdx = -1;
        double bestNcc = -1.0;
        int nearestResolved = -1;
        double nearestResolvedDist = double.MaxValue;
        if (nccEnabled && prior.TemplateValid)
        {
            // During coast first evaluate the rigid gate so a valid tight-gate match keeps
            // priority over objects that only appear once the kinematic uncertainty gate
            // widens. A low-NCC tight-gate decoy must not shadow a valid match in the
            // widened gate, so pass 0 only short-circuits on NCC >= NccBreakThreshold.
            int searchPasses = wasCoasting && gateRadius > KinematicGatePx + 1e-12 ? 2 : 1;
            double searchRadius = wasCoasting ? KinematicGatePx : gateRadius;
            for (int pass = 0; pass < searchPasses; pass++)
            {
                int passBestIdx = -1;
                double passBestNcc = -1.0;
                for (int b = 0; b < _blobCount; b++)
                {
                    IirBlob blob = _blobs[b];
                    if (blob.DiameterPx < ResolvedDiameterPx || !IsGatedCandidate(blob, hasPriorPolarity, priorSign, predU, predV, predValid, searchRadius))
                    {
                        continue;
                    }

                    if (dualBand && !SpectralCompatible(in spec, prior, blob))
                    {
                        continue;
                    }

                    double ncc = EvaluateNcc(in priorTemplate, _radBuf, blob.U, blob.V, NccSamplingStepPx(in blob, localFilter));
                    if (ncc > passBestNcc)
                    {
                        passBestNcc = ncc;
                        passBestIdx = b;
                    }

                    double dist = predValid ? Distance(blob.U, blob.V, predU, predV) : 0.0;
                    if (dist < nearestResolvedDist)
                    {
                        nearestResolvedDist = dist;
                        nearestResolved = b;
                    }
                }

                if (passBestIdx >= 0 && (!wasCoasting || passBestNcc >= spec.NccBreakThreshold))
                {
                    bestNccIdx = passBestIdx;
                    bestNcc = passBestNcc;
                    break;
                }

                if (pass + 1 < searchPasses)
                {
                    searchRadius = gateRadius;
                }
            }

            if (bestNccIdx >= 0)
            {
                selected = _blobs[bestNccIdx];
                selectedIndex = bestNccIdx;
                selectedResolved = true;
                nccValue = bestNcc;
                nccEvaluated = true;
                snrValue = BlobSnr(selected, sigma);
                return true;
            }

            // A valid resolved template must not silently fall back to a point blob (for
            // example a nearby flare or high-pass lobe) when no resolved silhouette remains
            // inside the coasting search gate. Keep coasting instead.
            if (wasCoasting)
            {
                return false;
            }
        }

        if (nccEnabled && !prior.TemplateValid)
        {
            for (int b = 0; b < _blobCount; b++)
            {
                IirBlob blob = _blobs[b];
                if (blob.DiameterPx < ResolvedDiameterPx || !IsGatedCandidate(blob, hasPriorPolarity, priorSign, predU, predV, predValid, gateRadius))
                {
                    continue;
                }

                if (dualBand && !SpectralCompatible(in spec, prior, blob))
                {
                    continue;
                }

                double dist = predValid ? Distance(blob.U, blob.V, predU, predV) : 0.0;
                if (dist < nearestResolvedDist)
                {
                    nearestResolvedDist = dist;
                    nearestResolved = b;
                }
            }

            if (nearestResolved >= 0)
            {
                selected = _blobs[nearestResolved];
                selectedIndex = nearestResolved;
                selectedResolved = true;
                snrValue = BlobSnr(selected, sigma);
                templateInit = true;
                return true;
            }
        }

        if (preferred >= 0 && (wasCoasting || prior.LastDiameterPx < ResolvedDiameterPx) &&
            (!dualBand || SpectralCompatible(in spec, prior, _blobs[preferred])))
        {
            IirBlob pb = _blobs[preferred];
            selected = pb;
            selectedIndex = preferred;
            selectedResolved = pb.DiameterPx >= ResolvedDiameterPx;
            snrValue = BlobSnr(pb, sigma);
            if (selectedResolved && nccEnabled)
            {
                nccValue = EvaluateNcc(in priorTemplate, _radBuf, pb.U, pb.V, NccSamplingStepPx(in pb, localFilter));
                nccEvaluated = true;
            }

            return true;
        }

        // Point regime or coarse centroid tracking: choose the brightest gated candidate whose
        // MWIR/SWIR ratio is compatible with the established target reference (when dual-band
        // gating is enabled). Without spectral gating a brighter flare inside the gate wins.
        int best = -1;
        double bestMag = -1.0;
        for (int b = 0; b < _blobCount; b++)
        {
            IirBlob blob = _blobs[b];
            if (!IsGatedCandidate(blob, hasPriorPolarity, priorSign, predU, predV, predValid, gateRadius))
            {
                continue;
            }

            if (dualBand && !SpectralCompatible(in spec, prior, blob))
            {
                continue;
            }

            if (blob.Magnitude > bestMag)
            {
                bestMag = blob.Magnitude;
                best = b;
            }
        }

        if (best < 0)
        {
            return false;
        }

        selected = _blobs[best];
        selectedIndex = best;
        selectedResolved = selected.DiameterPx >= ResolvedDiameterPx;
        snrValue = BlobSnr(selected, sigma);
        if (selectedResolved && nccEnabled)
        {
            if (prior.TemplateValid)
            {
                nccValue = EvaluateNcc(in priorTemplate, _radBuf, selected.U, selected.V, NccSamplingStepPx(in selected, localFilter));
                nccEvaluated = true;
            }
            else
            {
                templateInit = true;
            }
        }

        return true;
    }

    internal static double MinimumCompatibleSpectralRatio(in IrSeekerSpec spec, double referenceRatio) =>
        Math.Min(spec.TwoColorRatioThreshold, referenceRatio / TemplateAdaptMaxBrightnessRatio);

    // Adapt the reference only toward a cooler, accepted observation. A hotter component (for
    // example a nozzle/plume separation transient) is accepted but never raises the reference,
    // so the lower bound cannot ratchet upward and reject the target's normal return baseline.
    internal static double AdaptSpectralReference(in IrSeekerSpec spec, double referenceRatio, double observedRatio)
    {
        if (!(referenceRatio > 0.0) || !(observedRatio > 0.0) || !double.IsFinite(observedRatio) ||
            observedRatio >= referenceRatio || observedRatio < MinimumCompatibleSpectralRatio(in spec, referenceRatio))
        {
            return referenceRatio;
        }

        return referenceRatio + (0.05 * (observedRatio - referenceRatio));
    }

    // A tracking gate may reject hot-SWIR MTV-like flare candidates, but it must not reject a valid
    // target merely because its MWIR/SWIR ratio rises. Above the hot-source threshold, accept all
    // ratios; below it, retain only a bounded downward move relative to the established reference.
    // The absolute floor is not applied when the target's own reference is below it: dry-aircraft
    // signatures overlap the low-ratio MTV band, so for those targets the gate is track-relative.
    internal static bool SpectralCompatible(in IrSeekerSpec spec, Gen4IirState prior, IirBlob blob)
    {
        bool dualBand = (spec.IirCapabilityFlags & IirCapabilityFlags.DualBandSpectralGate) != 0;
        if (!dualBand || !prior.HasSpectralReference || !(prior.SpectralReferenceRatio > 0.0))
        {
            return true;
        }

        if (!blob.SpectralRatioValid || !(blob.SpectralRatio > 0.0) || !double.IsFinite(blob.SpectralRatio))
        {
            return false;
        }

        return blob.SpectralRatio >= MinimumCompatibleSpectralRatio(in spec, prior.SpectralReferenceRatio);
    }

    private static bool IsGatedCandidate(IirBlob blob, bool hasPriorPolarity, double priorSign, double predU, double predV, bool predValid, double gateRadius)
    {
        if (blob.Area <= 0 || !(blob.Magnitude > 0.0f) || blob.IsRingingHalo)
        {
            return false;
        }

        if (hasPriorPolarity && ((blob.Polarity >= 0 ? 1.0 : -1.0) != priorSign))
        {
            return false;
        }

        if (predValid && Distance(blob.U, blob.V, predU, predV) > gateRadius)
        {
            return false;
        }

        return true;
    }

    internal static double CoastReacquisitionGateRadiusPx(in IrSeekerSpec spec, bool wasCoasting, double coastElapsedS)
    {
        if (!wasCoasting || !(coastElapsedS > 0.0) || !(spec.IfovRad > 0.0))
        {
            return KinematicGatePx;
        }

        // A bounded maneuver uncertainty of 0.25 rad/s^2 gives angular displacement
        // 0.5*a*t^2 (dimensionally rad), converted to pixels and capped at 3/16 of the
        // scan half-FOV (the default cap is 6 px extra, reached around t~0.22 s).
        double angularUncertainty = 0.5 * CoastReacquisitionAngularAccelerationRadps2 * coastElapsedS * coastElapsedS;
        // FieldOfViewRad is the scan half-angle (full FOV = 2*FieldOfViewRad; default
        // IfovRad = 2*FieldOfViewRad/64), so 3/16 of it is 6 px of extra gate at default.
        double angularCap = spec.FieldOfViewRad * CoastReacquisitionUncertaintyHalfFovFraction;
        angularUncertainty = Math.Min(angularUncertainty, angularCap);
        if (!double.IsFinite(angularUncertainty) || !(angularUncertainty > 0.0))
        {
            return KinematicGatePx;
        }

        double extraPx = angularUncertainty / spec.IfovRad;
        if (!double.IsFinite(extraPx) || !(extraPx > 0.0))
        {
            return KinematicGatePx;
        }

        return KinematicGatePx + extraPx;
    }

    internal static double NccSamplingStepPx(in IirBlob blob, bool localFilter)
    {
        double extent = localFilter ? Math.Max(blob.RawDiameterPx, blob.DiameterPx) : blob.DiameterPx;
        if (!double.IsFinite(extent) || !(extent > 0.0))
        {
            extent = 0.0;
        }

        if (extent > N)
        {
            extent = N;
        }

        return Math.Max(1.0, extent / 8.0);
    }

    private static double Distance(double u0, double v0, double u1, double v1)
    {
        double du = u0 - u1;
        double dv = v0 - v1;
        return Math.Sqrt((du * du) + (dv * dv));
    }

    private static bool BrightnessJump(double current, double previous)
    {
        if (!(previous > 0.0) || !(current > 0.0))
        {
            return false;
        }

        double ratio = current / previous;
        return ratio > TemplateAdaptMaxBrightnessRatio || ratio < (1.0 / TemplateAdaptMaxBrightnessRatio);
    }

    private static double EstimateNoiseSigma(ReadOnlySpan<float> frame)
    {
        // Cheap stride-4 robust scale used only for the matched-filter SNR reported in diagnostics;
        // the detection threshold itself uses the full 256-sample Quickselect median/MAD.
        int n = 0;
        double[]? no = null;
        _ = no;
        Span<float> samples = stackalloc float[256];
        for (int y = 2; y < N; y += 4)
        {
            for (int x = 2; x < N; x += 4)
            {
                samples[n++] = frame[(y * N) + x];
            }
        }

        Span<float> work = stackalloc float[256];
        samples[..n].CopyTo(work);
        float median = SelectKth(work[..n], n / 2);
        for (int i = 0; i < n; i++)
        {
            work[i] = Math.Abs(samples[i] - median);
        }

        float mad = SelectKth(work[..n], n / 2);
        double sigma = MadToSigma * mad;
        return sigma > 1e-18 ? sigma : 1e-18;
    }

    // =====================================================================================
    // Stage 1: coarse background + bilinear upsample
    // =====================================================================================

    private void FillCoarseBackground(
        in IrSeekerSpec spec,
        in OpticalEnvironment environment,
        Vec3d sensorPositionM,
        Quatd q,
        Vec3d gateBody,
        Vec3d rightB,
        Vec3d downB,
        double ifov,
        bool dualBand)
    {
        _backgroundRayCount = BackgroundSampleCount;
        SpectralBandMask bands = dualBand
            ? SpectralBandMask.MwirCont | SpectralBandMask.MwirPlume | SpectralBandMask.Swir
            : SpectralBandMask.MwirCont | SpectralBandMask.MwirPlume;
        for (int gy = 0; gy < BackgroundGridSize; gy++)
        {
            double py = 7.5 + (16.0 * gy);
            for (int gx = 0; gx < BackgroundGridSize; gx++)
            {
                double px = 7.5 + (16.0 * gx);
                Vec3d dirBody = PixelToBodyDirection(px, py, gateBody, rightB, downB, ifov);
                Vec3d dirWorld = NormalizeOrZero(Rotate(q, dirBody));
                // Long-wave sky/space background saturates well before 300 km; a 40 km probe
                // (clamped by the environment's own background range) keeps the coarse grid
                // representative of the path radiance seen at operational slant ranges.
                double probe = Math.Min(environment.BackgroundMaxRangeM, BackgroundProbeRangeM);
                if (!(probe > 200.0) || !double.IsFinite(probe))
                {
                    probe = BackgroundProbeRangeM;
                }

                OpticalPathResult result = default;
                bool got = false;
                for (int attempt = 0; attempt < 3 && !got; attempt++)
                {
                    var request = new OpticalPathRequest
                    {
                        FromM = sensorPositionM,
                        ToM = new Vec3d(sensorPositionM.X + (dirWorld.X * probe), sensorPositionM.Y + (dirWorld.Y * probe), sensorPositionM.Z + (dirWorld.Z * probe)),
                        Bands = bands,
                        Target = default,
                        IfovRad = ifov,
                    };
                    result = OpticalPathIntegrator.Evaluate(in environment, in request);
                    if (!result.Occluded)
                    {
                        got = true;
                    }
                    else
                    {
                        probe *= 0.25;
                    }
                }

                int index = (gy * BackgroundGridSize) + gx;
                if (!got)
                {
                    _bgMwir[index] = 0.0f;
                    _bgSwir[index] = 0.0f;
                    continue;
                }

                double mwir = CleanNonNegative(result.GetBackgroundPixelIrradianceWm2(SpectralBand.MwirCont)) +
                    CleanNonNegative(result.GetBackgroundPixelIrradianceWm2(SpectralBand.MwirPlume));
                _bgMwir[index] = (float)mwir;
                _bgSwir[index] = dualBand ? (float)CleanNonNegative(result.GetBackgroundPixelIrradianceWm2(SpectralBand.Swir)) : 0.0f;
            }
        }
    }

    private void BilinearUpsampleBackground(bool dualBand)
    {
        for (int y = 0; y < N; y++)
        {
            double fy = ((y + 0.5) / 16.0) - 0.5;
            if (fy < 0.0)
            {
                fy = 0.0;
            }
            else if (fy > 3.0)
            {
                fy = 3.0;
            }

            int y0 = (int)fy;
            if (y0 > 2)
            {
                y0 = 2;
            }

            double ty = fy - y0;
            for (int x = 0; x < N; x++)
            {
                double fx = ((x + 0.5) / 16.0) - 0.5;
                if (fx < 0.0)
                {
                    fx = 0.0;
                }
                else if (fx > 3.0)
                {
                    fx = 3.0;
                }

                int x0 = (int)fx;
                if (x0 > 2)
                {
                    x0 = 2;
                }

                double tx = fx - x0;
                int i00 = (y0 * 4) + x0;
                int i10 = i00 + 1;
                int i01 = i00 + 4;
                int i11 = i01 + 1;
                double w00 = (1.0 - tx) * (1.0 - ty);
                double w10 = tx * (1.0 - ty);
                double w01 = (1.0 - tx) * ty;
                double w11 = tx * ty;
                int dst = (y * N) + x;
                _radBuf[dst] = (float)((w00 * _bgMwir[i00]) + (w10 * _bgMwir[i10]) + (w01 * _bgMwir[i01]) + (w11 * _bgMwir[i11]));
                _zBuf[dst] = float.MaxValue;
                if (dualBand)
                {
                    _spectralBuf[dst] = (float)((w00 * _bgSwir[i00]) + (w10 * _bgSwir[i10]) + (w01 * _bgSwir[i01]) + (w11 * _bgSwir[i11]));
                }
            }
        }
    }

    // =====================================================================================
    // Stage 2/3: projection and sorted primitive rasterization
    // =====================================================================================

    private int _projectedCount;

    private struct IirProjectedPrimitive
    {
        public int PrimitiveIndex;
        public double Range;
        public double U;
        public double V;
        public double RPx;
        public double EffRadiusM;
    }

    private void EnsurePrimitiveCapacity(int count)
    {
        if (_projected.Length >= count)
        {
            return;
        }

        int capacity = Math.Max(count, _projected.Length * 2);
        _projected = new IirProjectedPrimitive[capacity];
        _projectedGroup = new int[capacity];
        _groupPaths = new IirGroupPath[capacity];
    }

    private void ProjectPrimitives(
        ReadOnlySpan<RadiantPrimitive> primitives,
        Vec3d sensorPositionM,
        Quatd qInv,
        Vec3d gateBody,
        Vec3d rightB,
        Vec3d downB,
        double halfFovRad,
        double ifov)
    {
        EnsurePrimitiveCapacity(Math.Max(1, primitives.Length));
        _projectedCount = 0;
        for (int idx = 0; idx < primitives.Length; idx++)
        {
            RadiantPrimitive pr = primitives[idx];
            if (!IsFinite(pr.PositionM) || !double.IsFinite(pr.ProjectedAreaM2) || pr.ProjectedAreaM2 < 0.0)
            {
                continue;
            }

            double dx = pr.PositionM.X - sensorPositionM.X;
            double dy = pr.PositionM.Y - sensorPositionM.Y;
            double dz = pr.PositionM.Z - sensorPositionM.Z;
            double range = Math.Sqrt((dx * dx) + (dy * dy) + (dz * dz));
            if (!(range > 1e-6) || !double.IsFinite(range))
            {
                continue;
            }

            Vec3d dWorld = new(dx / range, dy / range, dz / range);
            Vec3d dBody = NormalizeOrZero(Rotate(qInv, dWorld));
            if (IsZero(dBody))
            {
                continue;
            }

            double f = Dot(dBody, gateBody);
            if (!(f > 1e-6))
            {
                continue;
            }

            double offU = Math.Atan2(Dot(dBody, rightB), f);
            double offV = Math.Atan2(Dot(dBody, downB), f);
            double areaRadiusM = Math.Sqrt(Math.Max(pr.ProjectedAreaM2, 0.0) / Pi);
            double effRadiusM = pr.GeometricRadiusM > areaRadiusM ? pr.GeometricRadiusM : areaRadiusM;
            double rAng = Math.Atan2(effRadiusM, range);
            if (Math.Abs(offU) > halfFovRad + rAng + (2.0 * ifov) || Math.Abs(offV) > halfFovRad + rAng + (2.0 * ifov))
            {
                continue;
            }

            _projected[_projectedCount++] = new IirProjectedPrimitive
            {
                PrimitiveIndex = idx,
                Range = range,
                U = 31.5 + (offU / ifov),
                V = 31.5 + (offV / ifov),
                RPx = rAng / ifov,
                EffRadiusM = effRadiusM,
            };
        }

        // Deterministic insertion sort by (range, primitive index): no comparer delegate, no allocation.
        for (int i = 1; i < _projectedCount; i++)
        {
            IirProjectedPrimitive key = _projected[i];
            int j = i - 1;
            while (j >= 0 && (_projected[j].Range > key.Range ||
                (_projected[j].Range == key.Range && _projected[j].PrimitiveIndex > key.PrimitiveIndex)))
            {
                _projected[j + 1] = _projected[j];
                j--;
            }

            _projected[j + 1] = key;
        }
    }

    private struct IirGroupPath
    {
        public bool Valid;
        public double TauCont;
        public double TauPlume;
        public double TauSwir;
        public double LbgCont;
        public double LbgPlume;
        public double LbgSwir;
        public double LpathCont;
        public double LpathPlume;
        public double LpathSwir;
    }

    private void EvaluatePrimitiveGroups(
        in IrSeekerSpec spec,
        in OpticalEnvironment environment,
        Vec3d sensorPositionM,
        ReadOnlySpan<RadiantPrimitive> primitives,
        bool dualBand)
    {
        _clusterPathQueryCount = 0;
        SpectralBandMask bands = dualBand
            ? SpectralBandMask.MwirCont | SpectralBandMask.MwirPlume | SpectralBandMask.Swir
            : SpectralBandMask.MwirCont | SpectralBandMask.MwirPlume;
        int k = 0;
        while (k < _projectedCount)
        {
            int group = _clusterPathQueryCount;
            double groupRange = _projected[k].Range;
            double rangeTolerance = Math.Max(20.0, 0.001 * groupRange);
            int end = k + 1;
            while (end < _projectedCount && Math.Abs(_projected[end].Range - groupRange) <= rangeTolerance)
            {
                end++;
            }

            RadiantPrimitive representative = primitives[_projected[k].PrimitiveIndex];
            var request = new OpticalPathRequest
            {
                FromM = sensorPositionM,
                ToM = representative.PositionM,
                Bands = bands,
                Target = representative,
                IfovRad = spec.IfovRad,
            };
            OpticalPathResult result = OpticalPathIntegrator.Evaluate(in environment, in request);
            _clusterPathQueryCount++;
            IirGroupPath path = default;
            if (!result.Occluded)
            {
                path.Valid = true;
                path.TauCont = CleanNonNegative(result.GetTransmittanceLin(SpectralBand.MwirCont));
                path.TauPlume = CleanNonNegative(result.GetTransmittanceLin(SpectralBand.MwirPlume));
                path.TauSwir = dualBand ? CleanNonNegative(result.GetTransmittanceLin(SpectralBand.Swir)) : 0.0;
                path.LbgCont = CleanNonNegative(result.GetBackgroundRadianceWm2Sr(SpectralBand.MwirCont));
                path.LbgPlume = CleanNonNegative(result.GetBackgroundRadianceWm2Sr(SpectralBand.MwirPlume));
                path.LbgSwir = dualBand ? CleanNonNegative(result.GetBackgroundRadianceWm2Sr(SpectralBand.Swir)) : 0.0;
                path.LpathCont = CleanNonNegative(result.GetPathRadianceWm2Sr(SpectralBand.MwirCont));
                path.LpathPlume = CleanNonNegative(result.GetPathRadianceWm2Sr(SpectralBand.MwirPlume));
                path.LpathSwir = dualBand ? CleanNonNegative(result.GetPathRadianceWm2Sr(SpectralBand.Swir)) : 0.0;
            }

            for (int j = k; j < end; j++)
            {
                _projectedGroup[j] = group;
            }

            if (group >= _groupPaths.Length)
            {
                // Grow-once guard for pathological primitive spans; never reached on warmed worlds.
                Array.Resize(ref _groupPaths, _projected.Length);
            }

            _groupPaths[group] = path;
            k = end;
        }
    }

    private void DrawProjectedPrimitive(
        in IrSeekerSpec spec,
        ReadOnlySpan<RadiantPrimitive> primitives,
        int primIndex,
        int projectedIndex,
        bool additive,
        bool dualBand,
        double omega)
    {
        IirProjectedPrimitive proj = _projected[projectedIndex];
        RadiantPrimitive pr = primitives[primIndex];
        IirGroupPath path = _groupPaths[_projectedGroup[projectedIndex]];
        if (!path.Valid)
        {
            return;
        }

        double area = Math.Max(pr.ProjectedAreaM2, 0.0);
        double range = proj.Range;
        double invR2 = 1.0 / (range * range);
        double iCont = CleanNonNegative(pr.GetIntensityWsr(SpectralBand.MwirCont));
        double iPlume = CleanNonNegative(pr.GetIntensityWsr(SpectralBand.MwirPlume));
        double iSwir = dualBand ? CleanNonNegative(pr.GetIntensityWsr(SpectralBand.Swir)) : 0.0;
        double eTgt = ((path.TauCont * iCont) + (path.TauPlume * iPlume)) * invR2;
        double eBgRemoved = ((path.TauCont * path.LbgCont) + (path.TauPlume * path.LbgPlume)) * area * invR2;
        double eSwirTgt = dualBand ? path.TauSwir * iSwir * invR2 : 0.0;
        double eSwirRemoved = dualBand ? path.TauSwir * path.LbgSwir * area * invR2 : 0.0;
        double rPx = proj.RPx;
        double u = proj.U;
        double v = proj.V;
        double z = range;
        bool unresolved = rPx < 0.75;

        if (unresolved)
        {
            double excessMain = additive ? eTgt : (eTgt - eBgRemoved);
            double excessSwir = dualBand ? (additive ? eSwirTgt : (eSwirTgt - eSwirRemoved)) : 0.0;
            double x0 = Math.Floor(u);
            double y0 = Math.Floor(v);
            double fx = u - x0;
            double fy = v - y0;
            for (int dy = 0; dy < 2; dy++)
            {
                int py = (int)y0 + dy;
                if ((uint)py >= N)
                {
                    continue;
                }

                double wy = dy == 0 ? 1.0 - fy : fy;
                for (int dx = 0; dx < 2; dx++)
                {
                    int px = (int)x0 + dx;
                    if ((uint)px >= N)
                    {
                        continue;
                    }

                    double wx = dx == 0 ? 1.0 - fx : fx;
                    double w = wx * wy;
                    int dst = (py * N) + px;
                    if (additive)
                    {
                        if (z < _zBuf[dst])
                        {
                            _radBuf[dst] += (float)(w * excessMain);
                            if (dualBand)
                            {
                                _spectralBuf[dst] += (float)(w * excessSwir);
                            }
                        }
                    }
                    else if (z < _zBuf[dst])
                    {
                        // Sub-pixel opaque solids are energy-conserving splats, not resolvable
                        // silhouettes. They must not write zBuf: writing depth here makes a tiny
                        // near nozzle/intake reject a later resolved fuselage (or punches a 2x2
                        // hole in it because the resolved disk tests the same depth buffer).
                        _radBuf[dst] += (float)(w * excessMain);
                        if (dualBand)
                        {
                            _spectralBuf[dst] += (float)(w * excessSwir);
                        }
                    }
                }
            }

            return;
        }

        // Resolved regime: per-pixel radiance contrast (W/m^2 per pixel) derived from total flux
        // divided by the projected pixel area, evaluated only on a deterministic scanline disk with
        // the top-left fill rule. Additive emitters never touch zBuf; only resolved opaque solids
        // replace the background and write zBuf for front-to-back occlusion.
        double normArea = additive && pr.GeometricRadiusM > 0.0
            ? Pi * proj.EffRadiusM * proj.EffRadiusM
            : area;
        double invArea = 1.0 / Math.Max(normArea, 1e-9);
        // Resolved additive emitters use the same surface-brightness normalization as resolved
        // opaque solids: (tau * I / area) * omega. eTgt already carries 1/R^2 for the unresolved
        // flux-conserving splat, so multiplying it here would attenuate resolved plumes/flares
        // by another 1/R^2 (about 10^6 at 1 km).
        double pixelMain = additive
            ? ((((path.TauCont * iCont) + (path.TauPlume * iPlume)) * invArea) * omega)
            : ((((path.TauCont * iCont) * invArea) + path.LpathCont) + (((path.TauPlume * iPlume) * invArea) + path.LpathPlume)) * omega;
        double pixelSwir = dualBand
            ? (additive
                ? ((path.TauSwir * iSwir) * invArea) * omega
                : (((path.TauSwir * iSwir) * invArea) + path.LpathSwir) * omega)
            : 0.0;
        int minX = (int)Math.Floor(u - rPx);
        int maxX = (int)Math.Ceiling(u + rPx);
        int minY = (int)Math.Floor(v - rPx);
        int maxY = (int)Math.Ceiling(v + rPx);
        if (minX < 0)
        {
            minX = 0;
        }

        if (maxX > N - 1)
        {
            maxX = N - 1;
        }

        if (minY < 0)
        {
            minY = 0;
        }

        if (maxY > N - 1)
        {
            maxY = N - 1;
        }

        double rSq = rPx * rPx;
        int covered = 0;
        for (int py = minY; py <= maxY; py++)
        {
            double dy = py - v;
            for (int px = minX; px <= maxX; px++)
            {
                double dx = px - u;
                double dSq = (dx * dx) + (dy * dy);
                bool inside = dSq < rSq || (dSq == rSq && (dx < 0.0 || (dx == 0.0 && dy < 0.0)));
                if (!inside)
                {
                    continue;
                }

                int dst = (py * N) + px;
                if (!additive && z < _zBuf[dst])
                {
                    _zBuf[dst] = (float)z;
                    _radBuf[dst] = (float)pixelMain;
                    if (dualBand)
                    {
                        _spectralBuf[dst] = (float)pixelSwir;
                    }
                }
                else if (additive && z < _zBuf[dst])
                {
                    _radBuf[dst] += (float)pixelMain;
                    if (dualBand)
                    {
                        _spectralBuf[dst] += (float)pixelSwir;
                    }
                }

                covered++;
            }
        }

        _ = covered;
    }

    // =====================================================================================
    // Stage 4: causal DIRCM/sun radial veiling glare
    // =====================================================================================

    private void AddDircmVeilingGlare(
        in IrSeekerSpec spec,
        ReadOnlySpan<DircmBeam> beams,
        in OpticalEnvironment environment,
        Vec3d sensorPositionM,
        Quatd q,
        Quatd qInv,
        Vec3d gateBody,
        Vec3d rightB,
        Vec3d downB,
        double ifov,
        bool dualBand)
    {
        for (int i = 0; i < beams.Length; i++)
        {
            DircmBeam beam = beams[i];
            if (!beam.Emitting || beam.Kind != DircmKind.Laser)
            {
                continue;
            }

            // Strictly causal physical link evaluation: never consume beam.Valid or the cued
            // victim's pre-baked OnDomeIrradianceWm2 diagnostic.
            if (!DircmKernel.EvaluateReceiverLink(in beam, sensorPositionM, q, in environment, out DircmReceiverLink link))
            {
                continue;
            }

            double eMwir = CleanNonNegative(link.OnDomeIrradianceWm2[(int)SpectralBand.MwirCont]) +
                CleanNonNegative(link.OnDomeIrradianceWm2[(int)SpectralBand.MwirPlume]);
            double eSwir = dualBand ? CleanNonNegative(link.OnDomeIrradianceWm2[(int)SpectralBand.Swir]) : 0.0;
            // The main frame is MWIR-only: MwirCont + MwirPlume. A dual-band SWIR halo is stamped
            // only into the separate spectral frame and never enters main saturation/AGC/CCL.
            double mainPeak = eMwir;
            if (!(mainPeak > 0.0) && !(eSwir > 0.0))
            {
                continue;
            }

            Vec3d sourceDir = NormalizeOrZero(Sub(beam.OriginM, sensorPositionM));
            if (IsZero(sourceDir))
            {
                sourceDir = NormalizeOrZero(Scale(beam.DirectionWorld, -1.0));
            }

            if (IsZero(sourceDir))
            {
                continue;
            }

            ProjectWorldDirection(sourceDir, qInv, gateBody, rightB, downB, ifov, out double srcU, out double srcV, out bool inFov);
            if (!inFov)
            {
                continue;
            }

            if (mainPeak > 0.0)
            {
                AddRadialGlare(_radBuf, srcU, srcV, mainPeak, spec.VeilingGlareRadiusPx, spec.VeilingGlareExponent);
                if (mainPeak > _veilingGlarePeakWm2)
                {
                    _veilingGlarePeakWm2 = mainPeak;
                }
            }

            if (dualBand && eSwir > 0.0)
            {
                AddRadialGlare(_spectralBuf, srcU, srcV, eSwir, spec.VeilingGlareRadiusPx, spec.VeilingGlareExponent);
            }
        }
    }

    private void AddSolarVeilingGlare(
        in IrSeekerSpec spec,
        in OpticalEnvironment environment,
        Vec3d sensorPositionM,
        Quatd q,
        Quatd qInv,
        Vec3d gateBody,
        Vec3d rightB,
        Vec3d downB,
        double ifov,
        bool dualBand)
    {
        Vec3d sunDir = NormalizeOrZero(environment.SunDirectionWorld);
        if (IsZero(sunDir))
        {
            return;
        }

        Vec3d boresightWorld = NormalizeOrZero(Rotate(q, gateBody));
        if (Dot(sunDir, boresightWorld) <= 0.0)
        {
            return;
        }

        double tauCont = CleanNonNegative(OpticalPathIntegrator.ComputeSunTransmittance(SpectralBand.MwirCont, sensorPositionM, in environment));
        double tauPlume = CleanNonNegative(OpticalPathIntegrator.ComputeSunTransmittance(SpectralBand.MwirPlume, sensorPositionM, in environment));
        double eMwir = (CleanNonNegative(environment.SunMwirContIrradianceWm2) * tauCont) +
            (CleanNonNegative(environment.SunMwirPlumeIrradianceWm2) * tauPlume);
        double eSwir = 0.0;
        if (dualBand)
        {
            double tauSwir = CleanNonNegative(OpticalPathIntegrator.ComputeSunTransmittance(SpectralBand.Swir, sensorPositionM, in environment));
            eSwir = CleanNonNegative(environment.SunSwirIrradianceWm2) * tauSwir;
        }

        double mainPeak = eMwir;
        if (!(mainPeak > 0.0) && !(dualBand && eSwir > 0.0))
        {
            return;
        }

        // The halo is stamped only when the attenuated solar disk lies inside the FPA field of view;
        // an unoccluded sun outside the field of view contributes no pixels (off-axis zero effect).
        ProjectWorldDirection(sunDir, qInv, gateBody, rightB, downB, ifov, out double srcU, out double srcV, out bool inFov);
        if (!inFov)
        {
            return;
        }

        if (mainPeak > 0.0)
        {
            AddRadialGlare(_radBuf, srcU, srcV, mainPeak, spec.VeilingGlareRadiusPx, spec.VeilingGlareExponent);
        }

        if (dualBand && eSwir > 0.0)
        {
            AddRadialGlare(_spectralBuf, srcU, srcV, eSwir, spec.VeilingGlareRadiusPx, spec.VeilingGlareExponent);
        }

        if (mainPeak > 0.0 && mainPeak > _sunGlarePeakWm2)
        {
            _sunGlarePeakWm2 = mainPeak;
        }
    }

    private static void AddRadialGlare(float[] buffer, double srcU, double srcV, double peakWm2, double radiusPx, double exponent)
    {
        double r0Sq = radiusPx * radiusPx;
        for (int y = 0; y < N; y++)
        {
            double dy = y - srcV;
            for (int x = 0; x < N; x++)
            {
                double dx = x - srcU;
                double rSq = (dx * dx) + (dy * dy);
                double halo = peakWm2 * Math.Pow(1.0 + (rSq / r0Sq), -exponent);
                if (double.IsFinite(halo) && halo > 0.0)
                {
                    buffer[(y * N) + x] += (float)halo;
                }
            }
        }
    }

    // =====================================================================================
    // Stage 5/6 helpers
    // =====================================================================================

    private static void BlurRadiance(float[] buffer, float[] scratch)
    {
        for (int y = 0; y < N; y++)
        {
            int row = y * N;
            for (int x = 0; x < N; x++)
            {
                int xl = x > 0 ? x - 1 : 0;
                int xr = x < N - 1 ? x + 1 : N - 1;
                scratch[row + x] = (0.25f * buffer[row + xl]) + (0.5f * buffer[row + x]) + (0.25f * buffer[row + xr]);
            }
        }

        for (int y = 0; y < N; y++)
        {
            int yu = y > 0 ? y - 1 : 0;
            int yd = y < N - 1 ? y + 1 : N - 1;
            int row = y * N;
            int rowU = yu * N;
            int rowD = yd * N;
            for (int x = 0; x < N; x++)
            {
                buffer[row + x] = (0.25f * scratch[rowU + x]) + (0.5f * scratch[row + x]) + (0.25f * scratch[rowD + x]);
            }
        }
    }

    private static void HighPass9x9(float[] source, float[] destination, float[] scratch)
    {
        for (int y = 0; y < N; y++)
        {
            int row = y * N;
            for (int x = 0; x < N; x++)
            {
                float sum = 0f;
                for (int k = -4; k <= 4; k++)
                {
                    int xx = x + k;
                    if (xx < 0)
                    {
                        xx = 0;
                    }
                    else if (xx >= N)
                    {
                        xx = N - 1;
                    }

                    sum += source[row + xx];
                }

                scratch[row + x] = sum * (1f / 9f);
            }
        }

        for (int y = 0; y < N; y++)
        {
            int row = y * N;
            for (int x = 0; x < N; x++)
            {
                float sum = 0f;
                for (int k = -4; k <= 4; k++)
                {
                    int yy = y + k;
                    if (yy < 0)
                    {
                        yy = 0;
                    }
                    else if (yy >= N)
                    {
                        yy = N - 1;
                    }

                    sum += scratch[(yy * N) + x];
                }

                destination[row + x] = source[row + x] - (sum * (1f / 9f));
            }
        }
    }

    private void ComputeRobustStats(ReadOnlySpan<float> frame, out double median, out double sigma)
    {
        int n = 0;
        for (int y = 2; y < N; y += 4)
        {
            for (int x = 2; x < N; x += 4)
            {
                _samples[n++] = frame[(y * N) + x];
            }
        }

        Array.Copy(_samples, _work, n);
        float medLow = SelectKth(_work, n, (n - 1) / 2);
        float medHigh = SelectKth(_work, n, n / 2);
        median = 0.5 * (medLow + medHigh);
        for (int i = 0; i < n; i++)
        {
            _madScratch[i] = Math.Abs(_samples[i] - (float)median);
        }

        float madLow = SelectKth(_madScratch, n, (n - 1) / 2);
        float madHigh = SelectKth(_madScratch, n, n / 2);
        double mad = 0.5 * (madLow + madHigh);
        sigma = MadToSigma * mad;
        if (!double.IsFinite(sigma) || sigma < 1e-18)
        {
            sigma = 1e-18;
        }
    }

    private void ComputeMedian(ReadOnlySpan<float> frame, out double median)
    {
        int n = 0;
        for (int y = 2; y < N; y += 4)
        {
            for (int x = 2; x < N; x += 4)
            {
                _work[n++] = frame[(y * N) + x];
            }
        }

        float low = SelectKth(_work, n, (n - 1) / 2);
        float high = SelectKth(_work, n, n / 2);
        median = 0.5 * (low + high);
    }

    /// <summary>In-place deterministic Quickselect; returns the k-th smallest element of the first <paramref name="length"/> entries.</summary>
    private static float SelectKth(float[] values, int length, int k)
    {
        int left = 0;
        int right = length - 1;
        while (left < right)
        {
            int mid = left + ((right - left) >> 1);
            float pivot = values[mid];
            int i = left;
            int j = right;
            while (i <= j)
            {
                while (values[i] < pivot)
                {
                    i++;
                }

                while (values[j] > pivot)
                {
                    j--;
                }

                if (i <= j)
                {
                    float tmp = values[i];
                    values[i] = values[j];
                    values[j] = tmp;
                    i++;
                    j--;
                }
            }

            if (k <= j)
            {
                right = j;
            }
            else if (k >= i)
            {
                left = i;
            }
            else
            {
                return values[k];
            }
        }

        return values[k];
    }

    private static float SelectKth(Span<float> values, int k)
    {
        int left = 0;
        int right = values.Length - 1;
        while (left < right)
        {
            int mid = left + ((right - left) >> 1);
            float pivot = values[mid];
            int i = left;
            int j = right;
            while (i <= j)
            {
                while (values[i] < pivot)
                {
                    i++;
                }

                while (values[j] > pivot)
                {
                    j--;
                }

                if (i <= j)
                {
                    float tmp = values[i];
                    values[i] = values[j];
                    values[j] = tmp;
                    i++;
                    j--;
                }
            }

            if (k <= j)
            {
                right = j;
            }
            else if (k >= i)
            {
                left = i;
            }
            else
            {
                return values[k];
            }
        }

        return values[k];
    }

    internal struct IirBlob
    {
        public int Area;
        public float Flux;
        public float Magnitude;
        public float Peak;
        public float U;
        public float V;
        public float BboxW;
        public float BboxH;
        public float DiameterPx;
        public float Compactness;
        public float RawMomentR2;
        public float RawDiameterPx;
        public float SpectralRatio;
        public bool SpectralRatioValid;
        public bool IsRingingHalo;
        public int Polarity;
    }

    private void LabelBlobs(
        ReadOnlySpan<float> frame,
        ReadOnlySpan<float> spectralFrame,
        ReadOnlySpan<float> rawFrame,
        double rawMedian,
        bool localFilter,
        bool dualBand,
        double median,
        double spectralMedian,
        double positiveLevel,
        double negativeLevel,
        double sigma)
    {
        for (int y = 0; y < N; y++)
        {
            ulong bitsPos = 0UL;
            ulong bitsNeg = 0UL;
            int row = y * N;
            for (int x = 0; x < N; x++)
            {
                float v = frame[row + x];
                if (v > positiveLevel)
                {
                    bitsPos |= 1UL << x;
                }
                else if (v < negativeLevel)
                {
                    bitsNeg |= 1UL << x;
                }
            }

            _mask[y] = bitsPos;
            _maskNeg[y] = bitsNeg;
        }

        Array.Fill(_labels, -1);
        _blobCount = 0;
        Span<int> queue = _queue;
        // Connected components are polarity-separated: a bright point flare's negative
        // high-pass ring must never chain onto (and inflate) a separate positive target
        // blob. Positive blobs are labelled first, then negative blobs, deterministically.
        for (int pass = 0; pass < 2; pass++)
        {
            ReadOnlySpan<ulong> mask = pass == 0 ? _mask : _maskNeg;
            for (int y = 0; y < N && _blobCount < MaxCclBlobs; y++)
            {
                ulong bits = mask[y];
                while (bits != 0UL && _blobCount < MaxCclBlobs)
                {
                    int x = BitOperations.TrailingZeroCount(bits);
                    bits &= bits - 1;
                    int start = (y * N) + x;
                    if (_labels[start] >= 0)
                    {
                        continue;
                    }

                    int blobIndex = _blobCount++;
                    int head = 0;
                    int tail = 0;
                    queue[tail++] = start;
                    _labels[start] = blobIndex;
                    double sum = 0.0;
                    double sumAbs = 0.0;
                    double sumU = 0.0;
                    double sumV = 0.0;
                    double peak = 0.0;
                    double peakSigned = 0.0;
                    double spectralSum = 0.0;
                    double rawSum = 0.0;
                    double rawSumX = 0.0;
                    double rawSumY = 0.0;
                    double rawNegSum = 0.0;
                    double rawNegSumX = 0.0;
                    double rawNegSumY = 0.0;
                    double rawSignedSum = 0.0;
                    int area = 0;
                    int minX = x;
                    int maxX = x;
                    int minY = y;
                    int maxY = y;
                    while (head < tail)
                    {
                        int p = queue[head++];
                        int py = p / N;
                        int px = p - (py * N);
                        double value = frame[p] - median;
                        double absValue = Math.Abs(value);
                        sum += value;
                        sumAbs += absValue;
                        sumU += absValue * px;
                        sumV += absValue * py;
                        if (absValue > peak)
                        {
                            peak = absValue;
                            peakSigned = value;
                        }

                        if (dualBand)
                        {
                            spectralSum += spectralFrame[p] - spectralMedian;
                        }

                        double rawSignal = rawFrame[p] - rawMedian;
                        if (rawSignal > 0.0)
                        {
                            rawSum += rawSignal;
                            rawSumX += rawSignal * px;
                            rawSumY += rawSignal * py;
                        }
                        else if (rawSignal < 0.0)
                        {
                            double dark = -rawSignal;
                            rawNegSum += dark;
                            rawNegSumX += dark * px;
                            rawNegSumY += dark * py;
                        }

                        rawSignedSum += rawSignal;

                        area++;
                        if (px < minX)
                        {
                            minX = px;
                        }

                        if (px > maxX)
                        {
                            maxX = px;
                        }

                        if (py < minY)
                        {
                            minY = py;
                        }

                        if (py > maxY)
                        {
                            maxY = py;
                        }

                        for (int ny = py - 1; ny <= py + 1; ny++)
                        {
                            if ((uint)ny >= N)
                            {
                                continue;
                            }

                            ulong rowBits = mask[ny];
                            for (int nx = px - 1; nx <= px + 1; nx++)
                            {
                                if ((uint)nx >= N || (nx == px && ny == py))
                                {
                                    continue;
                                }

                                if ((rowBits & (1UL << nx)) == 0UL)
                                {
                                    continue;
                                }

                                int np = (ny * N) + nx;
                                if (_labels[np] >= 0)
                                {
                                    continue;
                                }

                                _labels[np] = blobIndex;
                                queue[tail++] = np;
                            }
                        }
                    }

                    if (area <= 0)
                    {
                        _blobs[blobIndex] = default;
                        _blobCount--;
                        continue;
                    }

                    double inv = sumAbs > 1e-20 ? 1.0 / sumAbs : 0.0;
                    int polarity = peakSigned >= 0.0 ? 1 : -1;
                    double diameter = 2.0 * Math.Sqrt(area / Pi);
                    bool ringingHalo = false;
                    if (localFilter && polarity < 0)
                    {
                        double centerU = sumU * inv;
                        double centerV = sumV * inv;
                        bool touchesPositiveCore = false;
                        for (int q = 0; q < tail; q++)
                        {
                            int p = queue[q];
                            int py = p / N;
                            int px = p - (py * N);

                            if (!touchesPositiveCore)
                            {
                                for (int ny = py - 1; ny <= py + 1 && !touchesPositiveCore; ny++)
                                {
                                    if ((uint)ny >= N)
                                    {
                                        continue;
                                    }

                                    ulong rowBits = _mask[ny];
                                    for (int nx = px - 1; nx <= px + 1; nx++)
                                    {
                                        if ((uint)nx < N && (rowBits & (1UL << nx)) != 0UL)
                                        {
                                            touchesPositiveCore = true;
                                            break;
                                        }
                                    }
                                }
                            }
                        }

                        // A negative high-pass lobe touching a positive core is the ringing
                        // overshoot (or the cold side of a thermal step) unless its raw pixels
                        // are statistically darker than the local outer boundary background.
                        // Use the immediate boundary ring rather than a centroid annulus so
                        // elongated edge troughs cannot sample unrelated pixels far away.
                        if (touchesPositiveCore)
                        {
                            const int BoundaryMargin = 3;
                            int bgMinX = Math.Max(0, minX - BoundaryMargin);
                            int bgMaxX = Math.Min(N - 1, maxX + BoundaryMargin);
                            int bgMinY = Math.Max(0, minY - BoundaryMargin);
                            int bgMaxY = Math.Min(N - 1, maxY + BoundaryMargin);
                            int bgCount = 0;
                            double positiveOutlierLevel = median + (2.0 * sigma);
                            float[] boundarySamples = _blurScratch;
                            double blobMean = rawMedian + (rawSignedSum / Math.Max(1, area));
                            for (int py = bgMinY; py <= bgMaxY; py++)
                            {
                                int row = py * N;
                                ulong positiveBits = _mask[py];
                                for (int px = bgMinX; px <= bgMaxX; px++)
                                {
                                    int p = row + px;
                                    if (_labels[p] >= 0)
                                    {
                                        continue;
                                    }

                                    bool nearBlob = false;
                                    for (int oy = -BoundaryMargin; oy <= BoundaryMargin && !nearBlob; oy++)
                                    {
                                        int ny = py + oy;
                                        if ((uint)ny >= N)
                                        {
                                            continue;
                                        }

                                        int nrow = ny * N;
                                        for (int ox = -BoundaryMargin; ox <= BoundaryMargin; ox++)
                                        {
                                            int nx = px + ox;
                                            if ((uint)nx < N && _labels[nrow + nx] == blobIndex)
                                            {
                                                nearBlob = true;
                                                break;
                                            }
                                        }
                                    }

                                    if (!nearBlob)
                                    {
                                        continue;
                                    }

                                    if ((positiveBits & (1UL << px)) != 0UL)
                                    {
                                        continue;
                                    }

                                    // Exclude bright positive-residual outliers (warm cloud
                                    // edges, positive cores/wings) so a one-sided lobe or a
                                    // cold-side step trough cannot inflate the background.
                                    if (frame[p] > positiveOutlierLevel)
                                    {
                                        continue;
                                    }

                                    boundarySamples[bgCount++] = rawFrame[p];
                                }
                            }

                            bool genuineColdTarget = false;
                            if (bgCount > 0)
                            {
                                float q1Low = SelectKth(boundarySamples, bgCount, (bgCount - 1) / 4);
                                float q1High = SelectKth(boundarySamples, bgCount, bgCount / 4);
                                double localBg = 0.5 * (q1Low + q1High);
                                float medLow = SelectKth(boundarySamples, bgCount, (bgCount - 1) / 2);
                                float medHigh = SelectKth(boundarySamples, bgCount, bgCount / 2);
                                double localMedian = 0.5 * (medLow + medHigh);
                                for (int i = 0; i < bgCount; i++)
                                {
                                    boundarySamples[i] = Math.Abs(boundarySamples[i] - (float)localMedian);
                                }

                                float madLow = SelectKth(boundarySamples, bgCount, (bgCount - 1) / 2);
                                float madHigh = SelectKth(boundarySamples, bgCount, bgCount / 2);
                                double localSigma = MadToSigma * 0.5 * (madLow + madHigh);
                                double noiseSigma = Math.Max(sigma, localSigma);
                                double contrast = localBg - blobMean;
                                double contrastSigma = noiseSigma * Math.Sqrt((1.0 / Math.Max(1, area)) + (1.0 / bgCount));
                                genuineColdTarget = contrast > (4.0 * contrastSigma);
                            }

                            if (!genuineColdTarget)
                            {
                                // A genuine cold target on a hot background can have its
                                // entire immediate surround either thresholded positive or
                                // above the high-pass outlier level because the 9x9 box mean
                                // includes the cold target itself. Recover that hot ambient
                                // surround with a lower-quartile raw check that includes
                                // positive-mask pixels; halo/step rings still surround the
                                // lobe with cold sky on enough sides to keep Q1 at cold sky.
                                int ambientCount = 0;
                                for (int py = bgMinY; py <= bgMaxY; py++)
                                {
                                    int row = py * N;
                                    ulong positiveBits = _mask[py];
                                    for (int px = bgMinX; px <= bgMaxX; px++)
                                    {
                                        int p = row + px;
                                        if (_labels[p] >= 0 && (positiveBits & (1UL << px)) == 0UL)
                                        {
                                            continue;
                                        }

                                        bool nearBlob = false;
                                        for (int oy = -BoundaryMargin; oy <= BoundaryMargin && !nearBlob; oy++)
                                        {
                                            int ny = py + oy;
                                            if ((uint)ny >= N)
                                            {
                                                continue;
                                            }

                                            int nrow = ny * N;
                                            for (int ox = -BoundaryMargin; ox <= BoundaryMargin; ox++)
                                            {
                                                int nx = px + ox;
                                                if ((uint)nx < N && _labels[nrow + nx] == blobIndex)
                                                {
                                                    nearBlob = true;
                                                    break;
                                                }
                                            }
                                        }

                                        if (!nearBlob)
                                        {
                                            continue;
                                        }

                                        boundarySamples[ambientCount++] = rawFrame[p];
                                    }
                                }

                                if (ambientCount > 0)
                                {
                                    float q1Low = SelectKth(boundarySamples, ambientCount, (ambientCount - 1) / 4);
                                    float q1High = SelectKth(boundarySamples, ambientCount, ambientCount / 4);
                                    double localBg = 0.5 * (q1Low + q1High);
                                    float medLow = SelectKth(boundarySamples, ambientCount, (ambientCount - 1) / 2);
                                    float medHigh = SelectKth(boundarySamples, ambientCount, ambientCount / 2);
                                    double localMedian = 0.5 * (medLow + medHigh);
                                    for (int i = 0; i < ambientCount; i++)
                                    {
                                        boundarySamples[i] = Math.Abs(boundarySamples[i] - (float)localMedian);
                                    }

                                    float madLow = SelectKth(boundarySamples, ambientCount, (ambientCount - 1) / 2);
                                    float madHigh = SelectKth(boundarySamples, ambientCount, ambientCount / 2);
                                    double localSigma = MadToSigma * 0.5 * (madLow + madHigh);
                                    double noiseSigma = Math.Max(sigma, localSigma);
                                    double contrast = localBg - blobMean;
                                    double contrastSigma = noiseSigma * Math.Sqrt((1.0 / Math.Max(1, area)) + (1.0 / ambientCount));
                                    genuineColdTarget = contrast > (4.0 * contrastSigma);
                                }
                            }

                            ringingHalo = !genuineColdTarget;
                        }
                    }

                    double momentR2 = 0.0;
                    double rawWeightSum = polarity > 0 ? rawSum : rawNegSum;
                    double rawWeightX = polarity > 0 ? rawSumX : rawNegSumX;
                    double rawWeightY = polarity > 0 ? rawSumY : rawNegSumY;
                    if (rawWeightSum > 1e-20)
                    {
                        double rawU = rawWeightX / rawWeightSum;
                        double rawV = rawWeightY / rawWeightSum;
                        double moment = 0.0;
                        for (int q = 0; q < tail; q++)
                        {
                            int p = queue[q];
                            int py = p / N;
                            int px = p - (py * N);
                            double rawSignal = rawFrame[p] - rawMedian;
                            double w = polarity > 0 ? rawSignal : -rawSignal;
                            if (w > 0.0)
                            {
                                double dx = px - rawU;
                                double dy = py - rawV;
                                moment += w * ((dx * dx) + (dy * dy));
                            }
                        }

                        momentR2 = moment / rawWeightSum;
                        if (!double.IsFinite(momentR2) || momentR2 < 0.0)
                        {
                            momentR2 = 0.0;
                        }
                    }

                    double rimMomentDiameter = 2.0 * Math.Sqrt(Math.Max(0.0, momentR2));
                    double bboxDiameter = 0.5 * ((maxX - minX + 1) + (maxY - minY + 1));
                    double rawDiameter = Math.Max(bboxDiameter, rimMomentDiameter);
                    if (!double.IsFinite(rawDiameter))
                    {
                        rawDiameter = 0.0;
                    }
                    bool ratioValid = false;
                    double ratio = 0.0;
                    if (dualBand && sum > 0.0 && spectralSum > MinimumSpectralRatioDenominator)
                    {
                        double candidateRatio = sum / spectralSum;
                        float candidateRatioFloat = (float)candidateRatio;
                        if (double.IsFinite(candidateRatio) && float.IsFinite(candidateRatioFloat))
                        {
                            ratio = candidateRatio;
                            ratioValid = true;
                        }
                    }
                    _blobs[blobIndex] = new IirBlob
                    {
                        Area = area,
                        Flux = (float)sum,
                        // Total energy uses the absolute residual so opposite-sign high-pass
                        // ringing lobes around a bright silhouette cancel in Flux (signed contrast)
                        // but never cancel the matched-filter detection magnitude.
                        Magnitude = (float)sumAbs,
                        Peak = (float)peak,
                        U = (float)(sumU * inv),
                        V = (float)(sumV * inv),
                        BboxW = maxX - minX + 1,
                        BboxH = maxY - minY + 1,
                        DiameterPx = (float)diameter,
                        RawMomentR2 = (float)momentR2,
                        RawDiameterPx = (float)Math.Min(N, rawDiameter),
                        Compactness = (float)(area / (double)Math.Max(1, (maxX - minX + 1) * (maxY - minY + 1))),
                        SpectralRatio = (float)ratio,
                        SpectralRatioValid = ratioValid,
                        IsRingingHalo = ringingHalo,
                        Polarity = polarity,
                    };
                }
            }
        }

    }

    // =====================================================================================
    // Template, NCC and point-track helpers
    // =====================================================================================

    private static bool ExtractNormalizedPatch(ReadOnlySpan<float> frame, double u, double v, double stepPx, Span<float> patch)
    {
        double mean = 0.0;
        int idx = 0;
        for (int dy = -4; dy <= 4; dy++)
        {
            for (int dx = -4; dx <= 4; dx++)
            {
                double sx = u + (dx * stepPx);
                double sy = v + (dy * stepPx);
                double px = SampleBilinear(frame, sx, sy);
                patch[idx++] = (float)px;
                mean += px;
            }
        }

        mean /= 81.0;
        double normSq = 0.0;
        for (int i = 0; i < 81; i++)
        {
            double d = patch[i] - mean;
            patch[i] = (float)d;
            normSq += d * d;
        }

        if (!(normSq > 1e-20) || !double.IsFinite(normSq))
        {
            return false;
        }

        double inv = 1.0 / Math.Sqrt(normSq);
        for (int i = 0; i < 81; i++)
        {
            patch[i] = (float)(patch[i] * inv);
        }

        return true;
    }

    private static double EvaluateNcc(in IirTemplate9x9 template, ReadOnlySpan<float> frame, double u, double v, double stepPx)
    {
        if (!ExtractNormalizedPatch(frame, u, v, stepPx, _sharedPatch))
        {
            return 0.0;
        }

        double dot = 0.0;
        for (int i = 0; i < 81; i++)
        {
            dot += template[i] * _sharedPatch[i];
        }

        if (!double.IsFinite(dot))
        {
            return 0.0;
        }

        return Math.Clamp(dot, -1.0, 1.0);
    }

    [ThreadStatic]
    private static float[]? t_patch;

    private static float[] _sharedPatch => t_patch ??= new float[81];

    private static float SampleBilinear(ReadOnlySpan<float> frame, double x, double y)
    {
        if (x < 0.0)
        {
            x = 0.0;
        }
        else if (x > N - 1)
        {
            x = N - 1;
        }

        if (y < 0.0)
        {
            y = 0.0;
        }
        else if (y > N - 1)
        {
            y = N - 1;
        }

        int x0 = (int)Math.Floor(x);
        int y0 = (int)Math.Floor(y);
        int x1 = Math.Min(N - 1, x0 + 1);
        int y1 = Math.Min(N - 1, y0 + 1);
        double fx = x - x0;
        double fy = y - y0;
        double v00 = frame[(y0 * N) + x0];
        double v10 = frame[(y0 * N) + x1];
        double v01 = frame[(y1 * N) + x0];
        double v11 = frame[(y1 * N) + x1];
        return (float)(((1.0 - fx) * (1.0 - fy) * v00) + (fx * (1.0 - fy) * v10) + ((1.0 - fx) * fy * v01) + (fx * fy * v11));
    }

    private void UpdatePointTracks(ref IirBlobTrackSlots tracks, double frameDt, out int targetTrack, int priorTargetTrackIndex, bool preferExistingTarget)
    {
        IirBlobTrack[] nextTracks = _activeTracks;
        for (int i = 0; i < MaxPointTracks; i++)
        {
            nextTracks[i] = tracks[i];
        }

        for (int b = 0; b < _blobCount; b++)
        {
            _blobTrackSlot[b] = -1;
        }

        for (int t = 0; t < MaxPointTracks; t++)
        {
            _trackBlob[t] = -1;
        }

        // Match existing valid tracks to nearest unmatched point-regime blob.
        for (int t = 0; t < MaxPointTracks; t++)
        {
            IirBlobTrack track = nextTracks[t];
            if (!track.Valid)
            {
                continue;
            }

            double predU = track.U + (track.Du * frameDt);
            double predV = track.V + (track.Dv * frameDt);
            int bestBlob = -1;
            double bestDist = PointTrackGatePx;
            for (int b = 0; b < _blobCount; b++)
            {
                if (_blobTrackSlot[b] >= 0)
                {
                    continue;
                }

                IirBlob blob = _blobs[b];
                if (blob.IsRingingHalo || blob.DiameterPx >= ResolvedDiameterPx)
                {
                    continue;
                }

                double dist = Distance(blob.U, blob.V, predU, predV);
                if (dist <= bestDist)
                {
                    bestDist = dist;
                    bestBlob = b;
                }
            }

            if (bestBlob >= 0)
            {
                IirBlob blob = _blobs[bestBlob];
                float du = frameDt > 1e-9 ? (float)((blob.U - track.U) / frameDt) : track.Du;
                float dv = frameDt > 1e-9 ? (float)((blob.V - track.V) / frameDt) : track.Dv;
                du = Math.Clamp((0.5f * track.Du) + (0.5f * du), -4000f, 4000f);
                dv = Math.Clamp((0.5f * track.Dv) + (0.5f * dv), -4000f, 4000f);
                nextTracks[t] = track with
                {
                    Valid = true,
                    U = blob.U,
                    V = blob.V,
                    Du = du,
                    Dv = dv,
                    AreaPx = blob.Area,
                    Flux = blob.Magnitude,
                    PeakFlux = blob.Peak,
                    Compactness = blob.Compactness,
                    SpectralRatio = blob.SpectralRatio,
                    SpectralRatioValid = blob.SpectralRatioValid,
                    AgeFrames = track.AgeFrames + 1,
                    MissedFrames = 0,
                };
                _trackBlob[t] = bestBlob;
                _blobTrackSlot[bestBlob] = t;
            }
            else
            {
                uint missed = track.MissedFrames + 1;
                nextTracks[t] = missed > 3 ? default : track with { MissedFrames = missed };
            }
        }

        // Spawn tracks for unmatched point blobs into a free slot, else evict the stalest slot.
        for (int b = 0; b < _blobCount; b++)
        {
            if (_blobTrackSlot[b] >= 0)
            {
                continue;
            }

            IirBlob blob = _blobs[b];
            if (blob.IsRingingHalo || blob.DiameterPx >= ResolvedDiameterPx)
            {
                continue;
            }

            int slot = -1;
            for (int t = 0; t < MaxPointTracks; t++)
            {
                if (!nextTracks[t].Valid)
                {
                    slot = t;
                    break;
                }
            }

            if (slot < 0)
            {
                uint worstMiss = 0;
                uint youngestAge = uint.MaxValue;
                for (int t = 0; t < MaxPointTracks; t++)
                {
                    // Never evict a slot that matched a blob this frame: that would orphan the
                    // displaced blob's _blobTrackSlot mapping and alias it onto the new blob.
                    if (_trackBlob[t] >= 0)
                    {
                        continue;
                    }

                    IirBlobTrack candidate = nextTracks[t];
                    if (candidate.MissedFrames > worstMiss || (candidate.MissedFrames == worstMiss && candidate.AgeFrames < youngestAge))
                    {
                        worstMiss = candidate.MissedFrames;
                        youngestAge = candidate.AgeFrames;
                        slot = t;
                    }
                }
            }

            if (slot < 0)
            {
                continue;
            }

            nextTracks[slot] = new IirBlobTrack
            {
                Valid = true,
                U = blob.U,
                V = blob.V,
                Du = 0f,
                Dv = 0f,
                AreaPx = blob.Area,
                Flux = blob.Magnitude,
                PeakFlux = blob.Peak,
                Compactness = blob.Compactness,
                SpectralRatio = blob.SpectralRatio,
                SpectralRatioValid = blob.SpectralRatioValid,
                AgeFrames = 1,
                MissedFrames = 0,
            };
            _trackBlob[slot] = b;
            _blobTrackSlot[b] = slot;
        }

        for (int t = 0; t < MaxPointTracks; t++)
        {
            tracks[t] = nextTracks[t];
        }

        targetTrack = -1;
        if (preferExistingTarget && priorTargetTrackIndex >= 0 && priorTargetTrackIndex < MaxPointTracks)
        {
            IirBlobTrack existing = tracks[priorTargetTrackIndex];
            if (existing.Valid && existing.MissedFrames == 0 && _trackBlob[priorTargetTrackIndex] >= 0)
            {
                targetTrack = priorTargetTrackIndex;
            }
        }

        if (targetTrack < 0)
        {
            // Acquisition or lost target: choose the oldest currently matched point blob.
            uint bestAge = 0;
            for (int t = 0; t < MaxPointTracks; t++)
            {
                IirBlobTrack candidate = tracks[t];
                if (candidate.Valid && candidate.MissedFrames == 0 && candidate.AgeFrames > bestAge)
                {
                    bestAge = candidate.AgeFrames;
                    targetTrack = t;
                }
            }
        }

    }

    // =====================================================================================
    // Geometry and state helpers
    // =====================================================================================

    private static Gen4IirState ResetTrackState(Gen4IirState s)
    {
        return s with
        {
            LosDirWorld = default,
            LosRateWorldRadps = default,
            TrackCentroidDirBody = default,
            LastCentroidErrorRd = default,
            TrackSnr = 0.0,
            TrackFluxWm2 = 0.0,
            LastFluxMagnitude = 0.0,
            CoastTriggerCount = s.CoastTriggerCount,
            BreakLockCount = s.BreakLockCount,
            HasPixelReference = false,
            LastCentroidU = 0.0,
            LastCentroidV = 0.0,
            PixelVelU = 0.0,
            PixelVelV = 0.0,
            LastCentroidErrorPx = 0.0,
            LastDiameterPx = 0.0,
            ResolvedRegime = false,
            TemplateValid = false,
            Template = default,
            LastNcc = 0.0,
            NccEvaluated = false,
            Tracks = s.Tracks,
            TargetTrackIndex = -1,
            LastThetaRad = 0.0,
            ThetaFilteredRad = 0.0,
            ThetaRateFilteredRadps = 0.0,
            ThetaFilterInitialized = false,
            OpticalTgoS = 0.0,
            OpticalTgoValid = false,
            InertialCoastActive = false,
            CoastBySaturation = false,
            CoastByNcc = false,
            CoastElapsedS = 0.0,
            CoastStartTimeS = 0.0,
            CoastClearFrames = 0,
            BlobMissFrames = 0,
            TentativeValid = false,
            TentativeU = 0f,
            TentativeV = 0f,
            TentativeHits = 0,
            GimbalSlavingActive = false,
            HasSpectralReference = false,
            SpectralReferenceRatio = 0.0,
            LastSpectralRatio = 0.0,
            PublishedClosingSpeedMps = 0.0,
            PublishedClosingSource = ClosingSpeedSource.NominalConstant,
        };
    }

    private static bool IsCoastAuthorized(in IrSeekerSpec spec, bool digitalHybridGnc, bool imuInsActive)
    {
        return (spec.IirCapabilityFlags & IirCapabilityFlags.InsTerminalCoast) != 0 && digitalHybridGnc && imuInsActive;
    }

    private static Vec3d PixelToBodyDirection(double u, double v, Vec3d gateBody, Vec3d rightB, Vec3d downB, double ifov)
    {
        double du = (u - 31.5) * ifov;
        double dv = (v - 31.5) * ifov;
        return NormalizeOrZero(new Vec3d(
            gateBody.X + (rightB.X * du) + (downB.X * dv),
            gateBody.Y + (rightB.Y * du) + (downB.Y * dv),
            gateBody.Z + (rightB.Z * du) + (downB.Z * dv)));
    }

    private static Vec3d PixelToWorldDirection(double u, double v, Vec3d gateBody, Vec3d rightB, Vec3d downB, Quatd q, double ifov)
    {
        return NormalizeOrZero(Rotate(q, PixelToBodyDirection(u, v, gateBody, rightB, downB, ifov)));
    }

    private static void ProjectWorldDirection(
        Vec3d worldDir,
        Quatd qInv,
        Vec3d gateBody,
        Vec3d rightB,
        Vec3d downB,
        double ifov,
        out double u,
        out double v,
        out bool inFov)
    {
        Vec3d body = NormalizeOrZero(Rotate(qInv, worldDir));
        double f = Dot(body, gateBody);
        inFov = f > 1e-9;
        if (!inFov)
        {
            u = 0.0;
            v = 0.0;
            return;
        }

        double offU = Math.Atan2(Dot(body, rightB), f);
        double offV = Math.Atan2(Dot(body, downB), f);
        u = 31.5 + (offU / ifov);
        v = 31.5 + (offV / ifov);
        inFov = u >= -0.5 && u <= N - 0.5 && v >= -0.5 && v <= N - 0.5;
    }

    private static void BuildGimbalBasis(Vec3d boresightBody, out Vec3d right, out Vec3d down)
    {
        double proj = boresightBody.Y;
        Vec3d r = new(-boresightBody.X * proj, 1.0 - (boresightBody.Y * proj), -boresightBody.Z * proj);
        double rLen = Math.Sqrt(NormSq(r));
        if (rLen < 1e-6)
        {
            double projZ = boresightBody.Z;
            r = new Vec3d(-boresightBody.X * projZ, -boresightBody.Y * projZ, 1.0 - (boresightBody.Z * projZ));
            rLen = Math.Sqrt(NormSq(r));
            if (rLen < 1e-9)
            {
                r = new Vec3d(0.0, 1.0, 0.0);
                rLen = 1.0;
            }
        }

        right = new Vec3d(r.X / rLen, r.Y / rLen, r.Z / rLen);
        down = Cross(boresightBody, right);
    }

    private static Vec3d SlewGimbalBody(Vec3d currentBody, Vec3d desiredBody, double maxStepRad, double limitRad, out bool atLimit, out bool slewSaturated)
    {
        Vec3d current = IsZero(currentBody) ? new Vec3d(1, 0, 0) : NormalizeOrZero(currentBody);
        Vec3d desired = IsZero(desiredBody) ? current : NormalizeOrZero(desiredBody);
        ClampGimbalBody(ref desired, limitRad, out bool desiredClamped);
        double angle = AngleBetween(current, desired);
        atLimit = desiredClamped;
        slewSaturated = angle > maxStepRad + 1e-12;
        if (slewSaturated)
        {
            Vec3d axis = Cross(current, desired);
            double axisLen = Math.Sqrt(NormSq(axis));
            if (axisLen > 1e-12)
            {
                axis = Scale(axis, 1.0 / axisLen);
                desired = NormalizeOrZero(RotateAboutAxis(current, axis, maxStepRad));
            }
        }

        ClampGimbalBody(ref desired, limitRad, out bool resultClamped);
        if (resultClamped)
        {
            atLimit = true;
        }

        return desired;
    }

    private static void ClampGimbalBody(ref Vec3d body, double limitRad, out bool clamped)
    {
        double cosLimit = Math.Cos(limitRad);
        if (body.X >= cosLimit)
        {
            clamped = false;
            return;
        }

        double sinLimit = Math.Sin(limitRad);
        double sinAngle = Math.Sqrt(Math.Max(0.0, 1.0 - (body.X * body.X)));
        if (sinAngle < 1e-12)
        {
            body = new Vec3d(1, 0, 0);
        }
        else
        {
            double s = sinLimit / sinAngle;
            body = new Vec3d(cosLimit, body.Y * s, body.Z * s);
        }

        clamped = true;
    }

    private Gen4IirDiagnostics MakeFrameDiag(
        double satFraction,
        double agcGain,
        bool agcActive,
        double peak,
        int blobCount,
        bool saturationBreakFrame,
        bool nccEvaluatedFrame,
        bool nccBreakFrame,
        bool coastBySaturation,
        bool coastByNcc)
    {
        double maxSnr = 0.0;
        double maxMagnitude = 0.0;
        int maxArea = 0;
        double maxPeak = 0.0;
        for (int b = 0; b < _blobCount; b++)
        {
            IirBlob blob = _blobs[b];
            if (blob.Magnitude > maxMagnitude)
            {
                maxMagnitude = blob.Magnitude;
                maxArea = blob.Area;
                maxPeak = blob.Peak;
            }

            double snr = BlobSnr(blob, _frameSigma);
            if (snr > maxSnr)
            {
                maxSnr = snr;
            }
        }

        return new Gen4IirDiagnostics
        {
            FrameUpdated = true,
            FrameValid = true,
            SaturationFraction = satFraction,
            SaturationBreak = saturationBreakFrame,
            AgcGainLin = agcGain,
            AgcActive = agcActive,
            FramePeakFluxWm2 = peak,
            CclBlobCount = blobCount,
            NccEvaluated = nccEvaluatedFrame,
            NccBreak = nccBreakFrame,
            CoastBySaturation = coastBySaturation,
            CoastByNcc = coastByNcc,
            BackgroundRayCount = _backgroundRayCount,
            ClusterPathQueryCount = _clusterPathQueryCount,
            VeilingGlarePeakWm2 = _veilingGlarePeakWm2,
            SunGlarePeakWm2 = _sunGlarePeakWm2,
            DualBandGateActive = _dualBandActive,
            FrameMedianWm2 = _frameMedian,
            FrameMadSigmaWm2 = _frameSigma,
            MaxBlobSnr = maxSnr,
            MaxBlobMagnitudeWm2 = maxMagnitude,
            MaxBlobAreaPx = maxArea,
            MaxBlobPeakWm2 = maxPeak,
            ThresholdLevelWm2 = _frameThreshold,
        };
    }

    private Gen4IirDiagnostics DiagnosticsFromState(Gen4IirState state, bool tone, bool frameUpdated)
    {
        Gen4IirDiagnostics d = frameUpdated ? _frameDiag : default;
        return d with
        {
            FrameUpdated = frameUpdated,
            FrameValid = frameUpdated,
            Tone = tone,
            SaturationFraction = state.SaturationFraction,
            Ncc = state.LastNcc,
            NccEvaluated = state.NccEvaluated,
            AgcGainLin = state.AgcGain,
            FramePeakFluxWm2 = state.FramePeakFluxWm2,
            AngularDiameterRad = state.LastThetaRad,
            DiameterPx = state.LastDiameterPx,
            ExpansionRateRadps = state.ThetaRateFilteredRadps,
            OpticalTgoS = state.OpticalTgoS,
            OpticalTgoValid = state.OpticalTgoValid,
            ResolvedRegime = state.ResolvedRegime,
            InertialCoasting = state.Phase == IrSeekerPhase.Coasting && state.InertialCoastActive,
            GimbalSlavingActive = state.GimbalSlavingActive,
            GimbalAtLimit = state.GimbalAtLimit,
            SlewSaturated = state.SlewSaturated,
            CoastBySaturation = state.CoastBySaturation,
            CoastByNcc = state.CoastByNcc,
            CoastElapsedS = state.CoastElapsedS,
            CoastTriggerCount = state.CoastTriggerCount,
            BreakLockCount = state.BreakLockCount,
            FrameCount = state.FrameCount,
            TrackSnr = state.TrackSnr,
            SpectralRatio = state.LastSpectralRatio,
            TargetCentroidU = state.HasPixelReference ? state.LastCentroidU : 0.0,
            TargetCentroidV = state.HasPixelReference ? state.LastCentroidV : 0.0,
            ClosingSpeedMps = state.PublishedClosingSpeedMps,
            ClosingSpeedSource = state.PublishedClosingSource,
        };
    }

    // =====================================================================================
    // Deterministic xoshiro128+ and 3-uniform CLT normal
    // =====================================================================================

    private static void SeedXoshiro(ulong seed, out ulong s0, out ulong s1)
    {
        var sm = new SplitMix64(seed ^ 0xD1B54A32D192ED03UL);
        s0 = sm.NextUInt64();
        s1 = sm.NextUInt64();
        if (s0 == 0UL && s1 == 0UL)
        {
            s0 = 0x9E3779B97F4A7C15UL;
            s1 = 0xBF58476D1CE4E5B9UL;
        }
    }

    private static ulong NextXoshiro(ref ulong s0, ref ulong s1)
    {
        ulong first = s0;
        ulong second = s1;
        ulong output = unchecked(first + second);
        second ^= first;
        s0 = BitOperations.RotateLeft(first, 24) ^ second ^ (second << 16);
        s1 = BitOperations.RotateLeft(second, 37);
        return output;
    }

    private static double NextStandardNormal(ref ulong s0, ref ulong s1)
    {
        // Three independent 16-bit uniforms from xoshiro128+; sum-centred CLT with variance 1
        // and a hard support of [-3, 3] sigma (so a 3.5-MAD pixel threshold never fires on noise).
        ulong w0 = NextXoshiro(ref s0, ref s1);
        ulong w1 = NextXoshiro(ref s0, ref s1);
        double u0 = (w0 >> 48) * (1.0 / 65536.0);
        double u1 = ((w0 >> 32) & 0xFFFFUL) * (1.0 / 65536.0);
        double u2 = (w1 >> 48) * (1.0 / 65536.0);
        return (u0 + u1 + u2 - 1.5) * 2.0;
    }

    // =====================================================================================
    // Small vector helpers
    // =====================================================================================

    private static bool IsFinite(Vec3d v) => double.IsFinite(v.X) && double.IsFinite(v.Y) && double.IsFinite(v.Z);

    private static double CleanNonNegative(double v) => double.IsFinite(v) && v > 0.0 ? v : 0.0;

    private static double Dot(Vec3d a, Vec3d b) => (a.X * b.X) + (a.Y * b.Y) + (a.Z * b.Z);

    private static Vec3d Cross(Vec3d a, Vec3d b) => new(
        (a.Y * b.Z) - (a.Z * b.Y),
        (a.Z * b.X) - (a.X * b.Z),
        (a.X * b.Y) - (a.Y * b.X));

    private static Vec3d Add(Vec3d a, Vec3d b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);

    private static Vec3d Sub(Vec3d a, Vec3d b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);

    private static Vec3d Scale(Vec3d a, double s) => new(a.X * s, a.Y * s, a.Z * s);

    private static double NormSq(Vec3d a) => (a.X * a.X) + (a.Y * a.Y) + (a.Z * a.Z);

    private static bool IsZero(Vec3d a) => NormSq(a) < 1e-24;

    private static Vec3d NormalizeOrZero(Vec3d v)
    {
        if (!IsFinite(v))
        {
            return default;
        }

        double n = NormSq(v);
        if (!(n > 1e-24) || !double.IsFinite(n))
        {
            return default;
        }

        double inv = 1.0 / Math.Sqrt(n);
        return new Vec3d(v.X * inv, v.Y * inv, v.Z * inv);
    }

    private static double AngleBetween(Vec3d a, Vec3d b)
    {
        double c = Math.Clamp(Dot(a, b), -1.0, 1.0);
        return Math.Acos(c);
    }

    private static Vec3d ClampRate(Vec3d omega, double maxMagnitude)
    {
        if (!IsFinite(omega))
        {
            return default;
        }

        double mag = Math.Sqrt(NormSq(omega));
        if (!(mag > maxMagnitude) || mag <= 0.0)
        {
            return omega;
        }

        return Scale(omega, maxMagnitude / mag);
    }

    private static Vec3d Rotate(Quatd q, Vec3d v) => FrameRotation.Rotate(q, v);

    private static Quatd Conjugate(Quatd q) => new(-q.X, -q.Y, -q.Z, q.W);

    private static Quatd NormalizeQuaternion(Quatd q)
    {
        double n = (q.X * q.X) + (q.Y * q.Y) + (q.Z * q.Z) + (q.W * q.W);
        if (!double.IsFinite(n) || !(n > 1e-12))
        {
            throw new ArgumentOutOfRangeException(nameof(q), "Sensor body-to-world quaternion must be finite and nonzero.");
        }

        if (Math.Abs(n - 1.0) <= 1e-12)
        {
            return q;
        }

        double inv = 1.0 / Math.Sqrt(n);
        return new Quatd(q.X * inv, q.Y * inv, q.Z * inv, q.W * inv);
    }

    private static Vec3d RotateAboutAxis(Vec3d vector, Vec3d omega, double dt)
    {
        double mag = Math.Sqrt(NormSq(omega));
        if (!(mag > 0.0) || !double.IsFinite(mag) || dt == 0.0)
        {
            return vector;
        }

        double angle = mag * dt;
        double ax = omega.X / mag;
        double ay = omega.Y / mag;
        double az = omega.Z / mag;
        double c = Math.Cos(angle);
        double s = Math.Sin(angle);
        double dot = (ax * vector.X) + (ay * vector.Y) + (az * vector.Z);
        double cx = (ay * vector.Z) - (az * vector.Y);
        double cy = (az * vector.X) - (ax * vector.Z);
        double cz = (ax * vector.Y) - (ay * vector.X);
        return new Vec3d(
            (vector.X * c) + (cx * s) + (ax * dot * (1.0 - c)),
            (vector.Y * c) + (cy * s) + (ay * dot * (1.0 - c)),
            (vector.Z * c) + (cz * s) + (az * dot * (1.0 - c)));
    }
}
