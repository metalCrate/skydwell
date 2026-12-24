using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using SimCli;
using SimCore;
using SimCore.Contracts;
using Xunit;

namespace SimTests;

/// <summary>
/// Phase 4C acceptance coverage: 64x64 portable rasterizer, composable IIR capabilities,
/// live ImuIns coast, optical-expansion t_go, persistence and closed-loop SimWorld parity.
/// </summary>
public sealed class Phase4CIirRasterizerTests
{
    private const double Dt = 1.0 / 120.0;
    private const double ProximityRadiusM = 12.0;
    private const double ClosedLoopLaunchRangeM = 1500.0;
    private const double ClosedLoopTargetSpeedMps = 220.0;
    private const double ClosedLoopTargetThrottle = 0.85;
    private const double ClosedLoopAltitudeM = 5000.0;
    private const double ClosedLoopMissileSpeedMps = 300.0;
    private const ulong ClosedLoopSeed = 1234UL;
    private const string MtvFlareKey = "mtv.simdef";
    private const string SpectralFlareKey = "spectral.simdef";

    private static OpticalEnvironment NightEnvironment() => new()
    {
        Atmosphere = new AtmosphereService(5000.0, ReadOnlySpan<WindKnot>.Empty),
        SunDirectionWorld = new Vec3d(0.0, 0.0, -1.0),
    };

    private static RadiantPrimitive MakePrimitive(Vec3d position, double area, double mwir, double swir = 0.0, bool opaque = true)
    {
        var spectrum = default(SpectralBandValues);
        spectrum[(int)SpectralBand.MwirCont] = mwir;
        spectrum[(int)SpectralBand.Swir] = swir;
        return new RadiantPrimitive
        {
            PositionM = position,
            ProjectedAreaM2 = area,
            RadiusM = Math.Sqrt(area / Math.PI),
            IsOpaqueSolid = opaque,
            IntensitiesWsr = spectrum,
        };
    }

    private static bool EvalTick(
        IrSeekerSpec spec,
        ref IrSeekerState state,
        RadiantPrimitive[] primitives,
        DircmBeam[] beams,
        OpticalEnvironment env,
        Vec3d sensorPosition,
        Vec3d sensorVelocity,
        Quatd bodyToWorld,
        double time,
        double dt,
        out OrdnanceTrackEstimate estimate,
        out IrSeekerDiagnostics diagnostics,
        bool digitalHybridGnc = true,
        bool imuInsActive = true,
        ulong noiseSeed = 0,
        int cadencePhaseTicks = 0) =>
        IrSeekerKernel.Evaluate(
            in spec,
            in state,
            primitives,
            beams,
            in env,
            sensorPosition,
            sensorVelocity,
            bodyToWorld,
            time,
            dt,
            out state,
            out estimate,
            out diagnostics,
            iirRasterizer: null,
            digitalHybridGnc: digitalHybridGnc,
            imuInsActive: imuInsActive,
            noiseSeed: noiseSeed,
            cadencePhaseTicks: cadencePhaseTicks);

    [Fact]
    public void Gen4ResolvedClosingTargetStaysLockedAndPublishesAccurateOpticalTgo()
    {
        IrSeekerSpec spec = IrSeekerSpec.Default(IrSeekerKind.Gen4Iir);
        OpticalEnvironment env = NightEnvironment();
        Quatd identity = new(0.0, 0.0, 0.0, 1.0);
        const double dt = 1.0 / 30.0;
        const double closingTrue = 700.0;
        var primitives = new RadiantPrimitive[1];
        var noBeams = Array.Empty<DircmBeam>();
        IrSeekerState state = default;
        double minNcc = 1.0;
        int validTgoSamples = 0;
        int accurateSamples = 0;
        double maxAbsTgoError = 0.0;
        double maxOpticalDiameter = 0.0;
        bool everCoast = false;
        bool sawPositiveMeasuredClosure = false;
        var measured = new List<(double Time, double TrueTgo, double EstTgo, double DiameterPx, double Ncc, double Closing)>();
        for (int t = 0; t < 128; t++)
        {
            double time = t * dt;
            double range = Math.Max(300.0, 3000.0 - closingTrue * time);
            Vec3d sensorPos = new(300.0 * time, 0.0, 5000.0);
            Vec3d targetPos = new(sensorPos.X + range, 0.0, 5000.0);
            primitives[0] = MakePrimitive(targetPos, 20.0, 1000.0);
            bool tone = EvalTick(spec, ref state, primitives, noBeams, env, sensorPos, new Vec3d(300.0, 0.0, 0.0), identity, time, dt, out OrdnanceTrackEstimate est, out IrSeekerDiagnostics diag);
            if (t <= 1)
            {
                Assert.Equal(IrSeekerPhase.Searching, state.Phase);
            }
            if (t >= 4)
            {
                Assert.True(state.Phase == IrSeekerPhase.Locked && tone, $"Resolved closing target should stay locked at t={t} range={range:F1}; phase={state.Phase} tone={tone} ncc={diag.Ncc:F2} break={state.Iir.BreakLockCount}.");
            }

            Assert.Equal(0u, state.Iir.BreakLockCount);
            everCoast |= diag.InertialCoasting;
            if (diag.NccEvaluated)
            {
                minNcc = Math.Min(minNcc, diag.Ncc);
            }

            maxOpticalDiameter = Math.Max(maxOpticalDiameter, diag.OpticalDiameterPx);
            if (diag.OpticalTgoValid)
            {
                double trueTgo = range / closingTrue;
                if (t >= 100 && t <= 115)
                {
                    validTgoSamples++;
                    maxAbsTgoError = Math.Max(maxAbsTgoError, Math.Abs(diag.OpticalTgoS - trueTgo));
                    if (Math.Abs(diag.OpticalTgoS - trueTgo) <= 0.16 + (0.18 * trueTgo))
                    {
                        accurateSamples++;
                    }

                    measured.Add((time, trueTgo, diag.OpticalTgoS, diag.OpticalDiameterPx, diag.Ncc, est.ClosingSpeedMps));
                }

                Assert.Equal(ClosingSpeedSource.InsOrOpticalExpansion, est.ClosingSpeedSource);
                Assert.Equal(ClosingSpeedSource.InsOrOpticalExpansion, diag.ClosingSpeedSource);
                Assert.Equal(diag.OpticalTgoS, est.EstimatedTimeToGoS, 9);
                Assert.InRange(est.ClosingSpeedMps, 299.0, 301.0);
                if (est.ClosingSpeedMps > 0.0)
                {
                    sawPositiveMeasuredClosure = true;
                }
            }
            else
            {
                Assert.True(est.ClosingSpeedSource is ClosingSpeedSource.None or ClosingSpeedSource.NominalConstant, $"Before optical t_go is valid the publication must be nominal/unpublished, got {est.ClosingSpeedSource} at t={t}.");
            }
        }

        Assert.False(everCoast, "Resolved scale-growth tracking must not require inertial coast.");
        Assert.True(minNcc >= 0.85, $"NCC should stay high across resolved scale growth, min={minNcc:F3}.");
        Assert.True(validTgoSamples >= 8, $"Expected a late-terminal optical t_go window, samples={validTgoSamples}.");
        Assert.True(accurateSamples >= validTgoSamples - 2, $"Most late-terminal t_go estimates should be accurate: {accurateSamples}/{validTgoSamples}, maxErr={maxAbsTgoError:F3}.");
        Assert.True(sawPositiveMeasuredClosure, "Live sensor velocity toward the target must publish positive measured closing speed.");
        Assert.True(maxOpticalDiameter >= 15.0, $"Optical diameter should grow to tens of pixels, max={maxOpticalDiameter:F2}.");
        Assert.True(measured[^1].DiameterPx > measured[0].DiameterPx * 1.5, "Second-moment optical diameter must grow while closing.");
        Assert.True(measured[^1].TrueTgo < measured[0].TrueTgo, "True t_go must shrink over the measurement window.");

        // Counterfactual: disabling OpticalExpansionTgo leaves kinematic tracking intact but the
        // seeker must never publish an optical t_go or measured INS closure provenance.
        IrSeekerSpec noOptical = spec with { IirCapabilityFlags = spec.IirCapabilityFlags & ~IirCapabilityFlags.OpticalExpansionTgo };
        IrSeekerState cfState = default;
        for (int t = 0; t < 128; t++)
        {
            double time = t * dt;
            double range = Math.Max(300.0, 3000.0 - closingTrue * time);
            Vec3d sensorPos = new(300.0 * time, 0.0, 5000.0);
            primitives[0] = MakePrimitive(new Vec3d(sensorPos.X + range, 0.0, 5000.0), 20.0, 1000.0);
            _ = EvalTick(noOptical, ref cfState, primitives, noBeams, env, sensorPos, new Vec3d(300.0, 0.0, 0.0), identity, time, dt, out OrdnanceTrackEstimate cfEst, out IrSeekerDiagnostics cfDiag);
            Assert.False(cfDiag.OpticalTgoValid);
            Assert.Equal(0.0, cfDiag.OpticalTgoS);
            if (t >= 4)
            {
                Assert.Equal(ClosingSpeedSource.NominalConstant, cfEst.ClosingSpeedSource);
                Assert.Equal(ClosingSpeedSource.NominalConstant, cfDiag.ClosingSpeedSource);
            }
            Assert.Equal(0.0, cfEst.ClosingSpeedMps);
            Assert.Equal(0.0, cfEst.EstimatedTimeToGoS);
        }

        Assert.Equal(IrSeekerPhase.Locked, cfState.Phase);
        Assert.Equal(0u, cfState.Iir.BreakLockCount);
    }

    [Fact]
    public void Gen4LocalBackgroundFilterTracksAcrossCloudEdgeGradientCounterfactual()
    {
        var clouds = new CloudVolumeField(2);
        clouds.Add(new Vec3d(2000.0, 0.0, 4300.0), new Vec3d(90000.0, 60000.0, 5600.0), 5e-4);
        var env = new OpticalEnvironment
        {
            Atmosphere = new AtmosphereService(5000.0, ReadOnlySpan<WindKnot>.Empty),
            SunDirectionWorld = new Vec3d(0.0, 0.0, -1.0),
            Clouds = clouds,
        };
        Vec3d sensor = new(0.0, 0.0, 5000.0);
        Quatd q = FrameRotation.BodyToWorld(Math.PI / 2.0, 0.0, 0.0);
        IrSeekerSpec baseSpec = IrSeekerSpec.Default(IrSeekerKind.Gen4Iir);
        var profile = ThermalSourceProfile.DefaultAircraft with
        {
            PositionM = new Vec3d(5000.0, -20.0, 5000.0),
            VelocityMps = new Vec3d(0.85 * 320.0, 0.0, 0.0),
            BodyToWorld = q,
            Mach = 0.85,
            AfterburnerOn = false,
            ThrottleLin = 0.85,
        };
        var primitives = new RadiantPrimitive[64];
        int primitiveCount = ThermalSignatureModel.EvaluatePrimitives(new ReadOnlySpan<ThermalSourceProfile>(in profile), sensor, primitives);
        Assert.True(primitiveCount >= 1);
        Array.Resize(ref primitives, primitiveCount);
        var noBeams = Array.Empty<DircmBeam>();
        const double dt = 1.0 / 30.0;

        static (int FirstLock, bool AllLockedFromLock, IrSeekerState FinalState, IrSeekerDiagnostics FinalDiag, double MinThreshold, double MaxSigma) Run(
            IrSeekerSpec spec, RadiantPrimitive[] primitives, DircmBeam[] beams, OpticalEnvironment env, Vec3d sensor, Quatd q, double dt)
        {
            IrSeekerState state = default;
            int firstLock = -1;
            bool allLocked = true;
            double minThreshold = double.MaxValue;
            double maxSigma = 0.0;
            IrSeekerDiagnostics diag = default;
            for (int t = 0; t < 18; t++)
            {
                _ = EvalTick(spec, ref state, primitives, beams, env, sensor, default, q, t * dt, dt, out _, out diag);
                if (state.Phase == IrSeekerPhase.Locked && firstLock < 0)
                {
                    firstLock = t;
                }

                if (firstLock >= 0 && state.Phase != IrSeekerPhase.Locked)
                {
                    allLocked = false;
                }

                if (t >= 6)
                {
                    minThreshold = Math.Min(minThreshold, diag.ThresholdLevelWm2);
                    maxSigma = Math.Max(maxSigma, diag.FrameMadSigmaWm2);
                }
            }

            return (firstLock, allLocked, state, diag, minThreshold, maxSigma);
        }

        var withFilter = Run(baseSpec, primitives, noBeams, env, sensor, q, dt);
        Assert.True(withFilter.FirstLock >= 1 && withFilter.FirstLock <= 4, $"Local-background seeker should acquire quickly, firstLock={withFilter.FirstLock}.");
        Assert.True(withFilter.AllLockedFromLock, $"Local-background seeker should track across the cloud-edge gradient; final={withFilter.FinalState.Phase}, break={withFilter.FinalState.Iir.BreakLockCount}.");
        Assert.Equal(IrSeekerPhase.Locked, withFilter.FinalState.Phase);
        Assert.True(withFilter.FinalDiag.Tone);
        Assert.InRange(withFilter.FinalDiag.TargetCentroidU, 29.0, 35.0);
        Assert.InRange(withFilter.FinalDiag.TargetCentroidV, 29.0, 35.0);
        Assert.True(withFilter.MaxSigma < 1.2e-7, $"Residual sigma after local background subtraction should be read-noise scale, sigma={withFilter.MaxSigma:E3}.");
        Assert.True(withFilter.FinalDiag.MaxBlobSnr > 20.0, $"Tracked target SNR should be high, snr={withFilter.FinalDiag.MaxBlobSnr:F1}.");
        Assert.True(withFilter.FinalDiag.FrameMedianWm2 > -1.0e-7 && withFilter.FinalDiag.FrameMedianWm2 < 1.0e-7, $"High-pass residual median should be near zero, median={withFilter.FinalDiag.FrameMedianWm2:E3}.");

        // Counterfactual: without the 9x9 high-pass, the cloud-edge gradient dominates the
        // global MAD threshold and the target is never detected above it.
        IrSeekerSpec noFilter = baseSpec with { IirCapabilityFlags = baseSpec.IirCapabilityFlags & ~IirCapabilityFlags.LocalBackgroundFilter };
        var withoutFilter = Run(noFilter, primitives, noBeams, env, sensor, q, dt);
        Assert.Equal(-1, withoutFilter.FirstLock);
        Assert.Equal(IrSeekerPhase.Searching, withoutFilter.FinalState.Phase);
        Assert.False(withoutFilter.FinalDiag.Tone);
        Assert.True(withoutFilter.FinalDiag.ThresholdLevelWm2 > 3.0e-6, $"Gradient-only threshold should sit above the target peak, T={withoutFilter.FinalDiag.ThresholdLevelWm2:E3}.");
        Assert.Equal(0.0, withoutFilter.FinalDiag.MaxBlobMagnitudeWm2);
        Assert.True(withoutFilter.MaxSigma > withFilter.MaxSigma * 5.0, $"Global residual sigma should be gradient-dominated, global={withoutFilter.MaxSigma:E3} local={withFilter.MaxSigma:E3}.");
        Assert.Equal(0u, withoutFilter.FinalState.Iir.BreakLockCount);
        Assert.True(withoutFilter.FinalState.Iir.FrameCount >= 18ul);
    }

    private static DircmBeam MakeLaserBeam(Vec3d origin, Vec3d target, bool emitting = true, double powerW = 1000.0, double divergenceRad = 0.01)
    {
        double dx = target.X - origin.X;
        double dy = target.Y - origin.Y;
        double dz = target.Z - origin.Z;
        double length = Math.Sqrt((dx * dx) + (dy * dy) + (dz * dz));
        return new DircmBeam
        {
            Valid = false,
            Emitting = emitting,
            Kind = DircmKind.Laser,
            OriginM = origin,
            DirectionWorld = new Vec3d(dx / length, dy / length, dz / length),
            RangeM = length,
            EmissionBands = SpectralBandMask.MwirCont | SpectralBandMask.MwirPlume,
            PowerW = powerW,
            DivergenceRad = divergenceRad,
        };
    }

    [Fact]
    public void Gen4DircmPhysicalHaloSaturatesAndCoastsWithLiveImuInsThenReacquires()
    {
        IrSeekerSpec spec = IrSeekerSpec.Default(IrSeekerKind.Gen4Iir);
        OpticalEnvironment env = NightEnvironment();
        Vec3d sensor = new(0.0, 0.0, 5000.0);
        Quatd identity = new(0.0, 0.0, 0.0, 1.0);
        const double dt = 1.0 / 30.0;
        var primitives = new RadiantPrimitive[1];
        DircmBeam strong = MakeLaserBeam(new Vec3d(2000.0, 50.0, 5000.0), sensor);
        DircmBeam offAxis = MakeLaserBeam(new Vec3d(2000.0, 3000.0, 5000.0), sensor);
        var emptyBeams = Array.Empty<DircmBeam>();

        static (IrSeekerState State, List<(int Tick, IrSeekerDiagnostics Diag, OrdnanceTrackEstimate Est, IrSeekerPhase Phase)> Trace) Run(
            IrSeekerSpec spec, RadiantPrimitive[] primitives, DircmBeam[] beams, DircmBeam[] cleanBeams, OpticalEnvironment env, Vec3d sensor, Quatd q, double dt, bool imuInsActive, bool digitalHybridGnc, int ticks = 24)
        {
            IrSeekerState state = default;
            var trace = new List<(int, IrSeekerDiagnostics, OrdnanceTrackEstimate, IrSeekerPhase)>();
            for (int t = 0; t < ticks; t++)
            {
                bool on = t >= 8 && t <= 17;
                _ = EvalTick(spec, ref state, primitives, on ? beams : cleanBeams, env, sensor, default, q, t * dt, dt, out OrdnanceTrackEstimate est, out IrSeekerDiagnostics diag, digitalHybridGnc: digitalHybridGnc, imuInsActive: imuInsActive);
                trace.Add((t, diag, est, state.Phase));
            }

            return (state, trace);
        }

        // Baseline: resolved target at 800 m.
        var target = new[] { MakePrimitive(new Vec3d(800.0, 0.0, 5000.0), 20.0, 1000.0) };
        var live = Run(spec, target, new[] { strong }, emptyBeams, env, sensor, identity, dt, imuInsActive: true, digitalHybridGnc: true);
        var trace = live.Trace;
        Assert.Equal(IrSeekerPhase.Locked, live.State.Phase);
        Assert.True(trace[7].Diag.Tone);
        Assert.True(trace[7].Diag.AgcGainLin >= 0.999, $"Clean target should not engage AGC, gain={trace[7].Diag.AgcGainLin:F3}.");
        Assert.False(trace[7].Diag.AgcActive);
        int coastTicks = 0;
        for (int t = 8; t <= 17; t++)
        {
            (int tick, IrSeekerDiagnostics d, OrdnanceTrackEstimate _, IrSeekerPhase _) = trace[t];
            Assert.True(d.SaturationFraction > 0.60, $"Strong on-axis 1000 W laser halo must saturate >60% of the FPA at tick {tick}, sat={d.SaturationFraction:F3}.");
            Assert.True(d.SaturationBreak, $"SaturationBreak diagnostic at tick {tick}.");
            if (t == 8)
            {
                Assert.True(d.InertialCoastBySaturation, $"Coast entry by saturation at tick {tick}.");
                Assert.False(d.InertialCoastByNcc);
            }
            Assert.True(d.InertialCoasting);
            Assert.True(d.GimbalSlavingActive, $"Active gimbal slaving during live ImuIns coast at tick {tick}.");
            Assert.True(d.VeilingGlarePeakWm2 > 0.10, $"Physical causal DIRCM halo should be strong at tick {tick}, peak={d.VeilingGlarePeakWm2:E3}.");
            Assert.True(d.AgcActive && d.AgcGainLin < 0.5, $"AGC should compress a bright halo, gain={d.AgcGainLin:F3} active={d.AgcActive}.");
            Assert.Equal(1u, live.State.Iir.CoastTriggerCount);
            coastTicks++;
        }

        Assert.Equal(10, coastTicks);
        var after = trace[18];
        Assert.Equal(IrSeekerPhase.Locked, live.State.Phase);
        Assert.True(after.Diag.Tone);
        Assert.False(after.Diag.InertialCoasting);
        Assert.False(after.Diag.GimbalSlavingActive);
        Assert.False(after.Diag.AgcActive);
        Assert.Equal(1u, live.State.Iir.CoastTriggerCount);
        Assert.Equal(0u, live.State.Iir.BreakLockCount);
        Assert.True(after.Diag.FrameUpdated);
        Assert.InRange(after.Diag.TargetCentroidU, 29.0, 35.0);
        Assert.InRange(after.Diag.TargetCentroidV, 29.0, 35.0);
        for (int t = 18; t < 24; t++)
        {
            Assert.Equal(IrSeekerPhase.Locked, live.State.Phase);
            Assert.True(trace[t].Diag.Tone);
        }

        // Counterfactual A: jammed/absent ImuIns must not coast; saturation breaks the lock at once.
        var jammed = Run(spec, target, new[] { strong }, emptyBeams, env, sensor, identity, dt, imuInsActive: false, digitalHybridGnc: true);
        var jamDiag = jammed.Trace[8].Diag;
        Assert.True(jamDiag.SaturationFraction > 0.60);
        Assert.True(jamDiag.SaturationBreak);
        Assert.False(jamDiag.InertialCoasting);
        Assert.False(jamDiag.GimbalSlavingActive);
        Assert.Equal(IrSeekerPhase.Lost, jammed.Trace[8].Phase);
        Assert.Equal(1u, jammed.State.Iir.BreakLockCount);
        Assert.Equal(0u, jammed.State.Iir.CoastTriggerCount);
        Assert.False(jammed.Trace[8].Diag.Tone);

        // Counterfactual B: analog computer without DigitalHybridGnc cannot enter live ImuIns coast.
        var analog = Run(spec, target, new[] { strong }, emptyBeams, env, sensor, identity, dt, imuInsActive: true, digitalHybridGnc: false);
        var analogDiag = analog.Trace[8].Diag;
        Assert.False(analogDiag.InertialCoasting);
        Assert.False(analogDiag.GimbalSlavingActive);
        Assert.Equal(IrSeekerPhase.Lost, analog.Trace[8].Phase);
        Assert.Equal(1u, analog.State.Iir.BreakLockCount);
        Assert.Equal(0u, analog.State.Iir.CoastTriggerCount);

        // Counterfactual C: capability flag removed disables the coast for a live digital/INS seeker.
        IrSeekerSpec noCoast = spec with { IirCapabilityFlags = spec.IirCapabilityFlags & ~IirCapabilityFlags.InsTerminalCoast };
        var flaggedOff = Run(noCoast, target, new[] { strong }, emptyBeams, env, sensor, identity, dt, imuInsActive: true, digitalHybridGnc: true);
        Assert.False(flaggedOff.Trace[8].Diag.InertialCoasting);
        Assert.Equal(IrSeekerPhase.Lost, flaggedOff.Trace[8].Phase);
        Assert.Equal(1u, flaggedOff.State.Iir.BreakLockCount);

        // Off-axis emitter (outside 3.5 deg FOV) never enters the halo: no glare, no saturation, lock held.
        var off = Run(spec, target, new[] { offAxis }, emptyBeams, env, sensor, identity, dt, imuInsActive: true, digitalHybridGnc: true);
        for (int t = 8; t <= 17; t++)
        {
            Assert.Equal(0.0, off.Trace[t].Diag.VeilingGlarePeakWm2);
            Assert.True(off.Trace[t].Diag.SaturationFraction < 0.60);
            Assert.False(off.Trace[t].Diag.InertialCoasting);
        }

        Assert.Equal(IrSeekerPhase.Locked, off.State.Phase);
        Assert.Equal(0u, off.State.Iir.CoastTriggerCount);
        Assert.Equal(0u, off.State.Iir.BreakLockCount);

        // Causal link only: a stale cued OnDome diagnostic with Emitting=false or a non-laser
        // lamp must never contribute to the optical halo.
        var hugeOnDome = default(SpectralBandValues);
        hugeOnDome[(int)SpectralBand.MwirCont] = 1000.0;
        hugeOnDome[(int)SpectralBand.MwirPlume] = 1000.0;
        var nonEmitting = new DircmBeam
        {
            Valid = true,
            Emitting = false,
            Kind = DircmKind.Laser,
            OriginM = new Vec3d(2000.0, 50.0, 5000.0),
            DirectionWorld = new Vec3d(-1.0, 0.0, 0.0),
            RangeM = 1999.4,
            EmissionBands = SpectralBandMask.MwirCont | SpectralBandMask.MwirPlume,
            PowerW = 1000.0,
            DivergenceRad = 0.01,
            OnDomeIrradianceWm2 = hugeOnDome,
        };
        var stale = Run(spec, target, new[] { nonEmitting }, emptyBeams, env, sensor, identity, dt, imuInsActive: true, digitalHybridGnc: true);
        for (int t = 8; t <= 17; t++)
        {
            Assert.Equal(0.0, stale.Trace[t].Diag.VeilingGlarePeakWm2);
            Assert.True(stale.Trace[t].Diag.SaturationFraction < 0.60);
        }

        Assert.Equal(IrSeekerPhase.Locked, stale.State.Phase);
        DircmBeam lamp = strong with { Kind = DircmKind.ArcLamp };
        var lampRun = Run(spec, target, new[] { lamp }, emptyBeams, env, sensor, identity, dt, imuInsActive: true, digitalHybridGnc: true);
        for (int t = 8; t <= 17; t++)
        {
            Assert.Equal(0.0, lampRun.Trace[t].Diag.VeilingGlarePeakWm2);
        }

        Assert.Equal(IrSeekerPhase.Locked, lampRun.State.Phase);
        Assert.Equal(0u, lampRun.State.Iir.CoastTriggerCount);
    }

    [Fact]
    public void Gen4OverlappingFlaresDuringSixGCoastByNccWithLiveImuInsAndReacquire()
    {
        IrSeekerSpec baseSpec = IrSeekerSpec.Default(IrSeekerKind.Gen4Iir);
        OpticalEnvironment env = NightEnvironment();
        Vec3d sensor = new(0.0, 0.0, 5000.0);
        Quatd identity = new(0.0, 0.0, 0.0, 1.0);
        const double dt = 1.0 / 30.0;
        const double range = 1500.0;
        const double sixG = 6.0 * 9.80665;
        double pixelScale = range * baseSpec.IfovRad;
        var noBeams = Array.Empty<DircmBeam>();

        static Vec3d TargetPosition(double t, double range, double sixG) =>
            new(range, 0.5 * sixG * t * t, 5000.0 + (0.25 * sixG * t * t));

        static RadiantPrimitive[] Scene(double t, double range, double sixG, double pixelScale, double flareOffsetPx, bool flaresOn)
        {
            Vec3d target = TargetPosition(t, range, sixG);
            var primitives = new List<RadiantPrimitive>
            {
                MakePrimitive(target, 20.0, 1000.0),
            };
            if (flaresOn)
            {
                int[] signs = { 1, 1, -1, -1 };
                int[] signsV = { 1, -1, 1, -1 };
                double[] weights = { 1.0, 0.7, 1.3, 0.9 };
                for (int i = 0; i < 4; i++)
                {
                    Vec3d flare = new(
                        target.X,
                        target.Y + (signs[i] * flareOffsetPx * pixelScale),
                        target.Z + (signsV[i] * flareOffsetPx * pixelScale));
                    primitives.Add(MakePrimitive(flare, 1.0, 1000.0 * weights[i], opaque: false));
                }
            }

            return primitives.ToArray();
        }

        static (IrSeekerState State, List<(int Tick, IrSeekerDiagnostics Diag, OrdnanceTrackEstimate Est, IrSeekerPhase Phase, IrSeekerState Iir)> Trace) Run(
            IrSeekerSpec spec, OpticalEnvironment env, Vec3d sensor, Quatd q, double dt, double range, double sixG, double pixelScale,
            DircmBeam[] beams, double flareOffsetPx, int flareOnStart, int flareOnEnd, bool imuInsActive = true, bool digitalHybridGnc = true, ulong noiseSeed = 0)
        {
            IrSeekerState state = default;
            var trace = new List<(int, IrSeekerDiagnostics, OrdnanceTrackEstimate, IrSeekerPhase, IrSeekerState)>();
            for (int t = 0; t < 32; t++)
            {
                double time = t * dt;
                bool on = t >= flareOnStart && t <= flareOnEnd;
                RadiantPrimitive[] scene = Scene(time, range, sixG, pixelScale, flareOffsetPx, on);
                _ = EvalTick(spec, ref state, scene, beams, env, sensor, default, q, time, dt, out OrdnanceTrackEstimate est, out IrSeekerDiagnostics diag, digitalHybridGnc: digitalHybridGnc, imuInsActive: imuInsActive, noiseSeed: noiseSeed);
                trace.Add((t, diag, est, state.Phase, state));
            }

            return (state, trace);
        }

        // 6G weaving target with four overlapping additive flares (3 px offsets) from 0.4 s to 0.57 s.
        var overlap = Run(baseSpec, env, sensor, identity, dt, range, sixG, pixelScale, noBeams, flareOffsetPx: 3.0, flareOnStart: 12, flareOnEnd: 16);
        var tr = overlap.Trace;
        for (int t = 0; t < 2; t++)
        {
            Assert.Equal(IrSeekerPhase.Searching, tr[t].Phase);
        }

        for (int t = 2; t < 11; t++)
        {
            Assert.Equal(IrSeekerPhase.Locked, tr[t].Phase);
            Assert.True(tr[t].Diag.Tone, $"Clean 6G tracking tick {t}.");
            Assert.False(tr[t].Diag.InertialCoasting);
        }

        Assert.True(tr[11].Diag.ResolvedRegime && tr[11].Diag.NccEvaluated);
        Assert.True(tr[11].Diag.Ncc > 0.85, $"Pre-flare silhouette NCC should be high, ncc={tr[11].Diag.Ncc:F3}.");
        bool sawNccCoast = false;
        bool sawSlaving = false;
        double minNccDuringOverlap = 1.0;
        for (int t = 12; t <= 16; t++)
        {
            minNccDuringOverlap = Math.Min(minNccDuringOverlap, tr[t].Diag.Ncc);
            if (t == 12)
            {
                Assert.True(tr[t].Diag.NccEvaluated && tr[t].Diag.Ncc < baseSpec.NccBreakThreshold, $"Overlapping flares should pull NCC below {baseSpec.NccBreakThreshold}, ncc={tr[t].Diag.Ncc:F3}.");
                Assert.True(tr[t].Diag.NccBreak);
                Assert.True(tr[t].Diag.InertialCoastByNcc, "NCC loss must trigger the live ImuIns coast branch.");
                Assert.False(tr[t].Diag.InertialCoastBySaturation);
                Assert.Equal(IrSeekerPhase.Coasting, tr[t].Phase);
                sawNccCoast = true;
            }

            if (tr[t].Phase == IrSeekerPhase.Coasting)
            {
                Assert.True(tr[t].Diag.InertialCoasting);
                Assert.True(tr[t].Diag.GimbalSlavingActive, $"Gimbal must slave to predicted LOS while coasting, tick {t}.");
                sawSlaving = true;
            }
            else
            {
                // If the brief overlap clears before coast expiry, reacquisition on the clean
                // silhouette is acceptable and still leaves BreakLockCount at zero.
                Assert.Equal(IrSeekerPhase.Locked, tr[t].Phase);
            }
        }

        Assert.True(sawNccCoast && sawSlaving, $"Expected NCC coast with gimbal slaving; sawNcc={sawNccCoast} slaving={sawSlaving} minNcc={minNccDuringOverlap:F3}.");
        bool sawCoastPropagation = false;
        for (int t = 13; t <= 16; t++)
        {
            if (tr[t - 1].Phase != IrSeekerPhase.Coasting || tr[t].Phase != IrSeekerPhase.Coasting)
            {
                continue;
            }

            IrSeekerState previousCoast = tr[t - 1].Iir;
            IrSeekerState currentCoast = tr[t].Iir;
            double movedRad = AngleRad(previousCoast.LosDirWorld, currentCoast.LosDirWorld);
            Assert.True(movedRad > 1e-6, $"Rendered coast tick {t} must propagate the held inertial LOS, moved={movedRad:E3} rad.");
            Assert.True(currentCoast.CoastElapsedS > previousCoast.CoastElapsedS);
            Assert.True(AngleRad(currentCoast.LosDirWorld, currentCoast.TrackCentroidDirBody) < 1e-9, "Coast centroid prediction must follow the propagated LOS.");
            sawCoastPropagation = true;
        }

        Assert.True(sawCoastPropagation, "Expected consecutive rendered coast frames to verify live INS LOS propagation.");
        Assert.Equal(IrSeekerPhase.Locked, tr[17].Phase);
        Assert.True(tr[17].Diag.Tone, "Clean silhouette after flare burn-out should reacquire immediately.");
        Assert.False(tr[17].Diag.InertialCoasting);
        Assert.False(tr[17].Diag.GimbalSlavingActive);
        Assert.Equal(1u, overlap.State.Iir.CoastTriggerCount);
        Assert.Equal(0u, overlap.State.Iir.BreakLockCount);
        for (int t = 17; t < 32; t++)
        {
            Assert.Equal(IrSeekerPhase.Locked, tr[t].Phase);
            Assert.True(tr[t].Diag.Tone, $"Post-reacquire tracking tick {t}.");
        }

        // Counterfactual A: removing InsTerminalCoast turns the NCC loss into an immediate lock break.
        IrSeekerSpec noCoast = baseSpec with { IirCapabilityFlags = baseSpec.IirCapabilityFlags & ~IirCapabilityFlags.InsTerminalCoast };
        var noCoastRun = Run(noCoast, env, sensor, identity, dt, range, sixG, pixelScale, noBeams, flareOffsetPx: 3.0, flareOnStart: 12, flareOnEnd: 16);
        Assert.True(noCoastRun.Trace[12].Diag.NccEvaluated && noCoastRun.Trace[12].Diag.Ncc < baseSpec.NccBreakThreshold);
        Assert.True(noCoastRun.Trace[12].Diag.NccBreak);
        Assert.Equal(IrSeekerPhase.Lost, noCoastRun.Trace[12].Phase);
        Assert.False(noCoastRun.Trace[12].Diag.Tone);
        Assert.False(noCoastRun.Trace[12].Diag.InertialCoasting);
        Assert.False(noCoastRun.Trace[12].Diag.GimbalSlavingActive);
        Assert.True(noCoastRun.State.Iir.BreakLockCount >= 1u);
        Assert.Equal(0u, noCoastRun.State.Iir.CoastTriggerCount);
        bool sawAnyCoast = false;
        foreach (var item in noCoastRun.Trace)
        {
            sawAnyCoast |= item.Diag.InertialCoasting;
        }

        Assert.False(sawAnyCoast);

        // Counterfactual B: jammed/absent ImuIns cannot coast even with a digital hybrid computer.
        var jammed = Run(baseSpec, env, sensor, identity, dt, range, sixG, pixelScale, noBeams, flareOffsetPx: 3.0, flareOnStart: 12, flareOnEnd: 16, imuInsActive: false);
        Assert.Equal(IrSeekerPhase.Lost, jammed.Trace[12].Phase);
        Assert.False(jammed.Trace[12].Diag.InertialCoasting);
        Assert.False(jammed.Trace[12].Diag.GimbalSlavingActive);
        Assert.True(jammed.State.Iir.BreakLockCount >= 1u);
        Assert.Equal(0u, jammed.State.Iir.CoastTriggerCount);

        // Counterfactual C: analog rate-loop computer cannot enter the digital live-INS coast.
        var analog = Run(baseSpec, env, sensor, identity, dt, range, sixG, pixelScale, noBeams, flareOffsetPx: 3.0, flareOnStart: 12, flareOnEnd: 16, digitalHybridGnc: false);
        Assert.Equal(IrSeekerPhase.Lost, analog.Trace[12].Phase);
        Assert.False(analog.Trace[12].Diag.InertialCoasting);
        Assert.False(analog.Trace[12].Diag.GimbalSlavingActive);
        Assert.True(analog.State.Iir.BreakLockCount >= 1u);
        Assert.Equal(0u, analog.State.Iir.CoastTriggerCount);

        // Separated salvo (>5 px offsets): flares fall outside the 4 px kinematic gate and never capture.
        var separated = Run(baseSpec, env, sensor, identity, dt, range, sixG, pixelScale, noBeams, flareOffsetPx: 10.0, flareOnStart: 12, flareOnEnd: 16);
        for (int t = 2; t < 32; t++)
        {
            IrSeekerDiagnostics sd = separated.Trace[t].Diag;
            Assert.True(separated.Trace[t].Phase == IrSeekerPhase.Locked, $"Separated flares must not capture; tick {t} phase={separated.Trace[t].Phase} ncc={sd.Ncc:F2} nccEval={sd.NccEvaluated} resolved={sd.ResolvedRegime} ccl={sd.CclBlobCount} area={sd.MaxBlobAreaPx} peak={sd.MaxBlobPeakWm2:E3} framePeak={sd.FramePeakFluxWm2:E3} agc={sd.AgcActive}/{sd.AgcGainLin:F2} sat={sd.SaturationFraction:F3} ctr=({sd.TargetCentroidU:F1},{sd.TargetCentroidV:F1}).");
            Assert.True(separated.Trace[t].Diag.Tone, $"Separated flares must not capture, tick {t}.");
            Assert.False(separated.Trace[t].Diag.InertialCoasting);
            Assert.True(separated.Trace[t].Diag.TargetCentroidU > 28.0 && separated.Trace[t].Diag.TargetCentroidU < 36.0);
        }

        Assert.Equal(0u, separated.State.Iir.CoastTriggerCount);
        Assert.Equal(0u, separated.State.Iir.BreakLockCount);

        // Capture-rate gate: with the advanced multi-blob/dual-band preset, a separated salvo
        // (>5 px offsets, here 6/8/10 px) must capture the track in at most 5% of seeded trials.
        IrSeekerSpec advanced = baseSpec with { IirCapabilityFlags = IirCapabilityPresets.AdvancedMultiBlobDualBand };
        foreach (double offsetPx in new[] { 6.0, 8.0, 10.0 })
        {
            int captures = 0;
            const int trials = 20;
            for (ulong seed = 1; seed <= trials; seed++)
            {
                var trial = Run(advanced, env, sensor, identity, dt, range, sixG, pixelScale, noBeams, flareOffsetPx: offsetPx, flareOnStart: 12, flareOnEnd: 16, noiseSeed: seed);
                bool captured = trial.State.Iir.CoastTriggerCount > 0 || trial.State.Iir.BreakLockCount > 0;
                for (int t = 2; t < 32; t++)
                {
                    IrSeekerDiagnostics d = trial.Trace[t].Diag;
                    if (trial.Trace[t].Phase != IrSeekerPhase.Locked || !d.Tone ||
                        Math.Abs(d.TargetCentroidU - 31.5) > 2.5 || Math.Abs(d.TargetCentroidV - 31.5) > 2.5)
                    {
                        captured = true;
                    }
                }

                if (captured)
                {
                    captures++;
                }
            }

            Assert.True(captures * 100 <= trials * 5, $"Separated {offsetPx} px salvo capture rate must be <=5%: {captures}/{trials}.");
        }
    }

    [Fact]
    public void Gen4DualBandSpectralGateRejectsBrightSwirFlareWithinGateCounterfactual()
    {
        IrSeekerSpec baseSpec = IrSeekerSpec.Default(IrSeekerKind.Gen4Iir);
        IrSeekerSpec dual = baseSpec with
        {
            IirCapabilityFlags = baseSpec.IirCapabilityFlags | IirCapabilityFlags.DualBandSpectralGate | IirCapabilityFlags.MultiBlobPersistence,
        };
        IrSeekerSpec noDual = baseSpec with
        {
            IirCapabilityFlags = (baseSpec.IirCapabilityFlags | IirCapabilityFlags.MultiBlobPersistence) & ~IirCapabilityFlags.DualBandSpectralGate,
        };
        OpticalEnvironment env = NightEnvironment();
        Vec3d sensor = new(0.0, 0.0, 5000.0);
        Quatd identity = new(0.0, 0.0, 0.0, 1.0);
        const double dt = 1.0 / 30.0;
        const double range = 5000.0;
        double pixelScale = range * baseSpec.IfovRad;
        var noBeams = Array.Empty<DircmBeam>();

        static RadiantPrimitive[] Scene(double pixelScale, double range, bool flareOn, double flareOffsetPx)
        {
            var primitives = new List<RadiantPrimitive>
            {
                // Unresolved point-regime MWIR/ SWIR target: spectral ratio ~ 2.0.
                MakePrimitive(new Vec3d(range, 0.0, 5000.0), 1.0, 400.0, swir: 200.0, opaque: false),
            };
            if (flareOn)
            {
                // Brighter MWIR and overwhelmingly SWIR flare 4 px away inside the 4 px track gate.
                primitives.Add(MakePrimitive(new Vec3d(range, flareOffsetPx * pixelScale, 5000.0), 1.0, 700.0, swir: 15000.0, opaque: false));
            }

            return primitives.ToArray();
        }

        static (IrSeekerState State, List<(int Tick, IrSeekerDiagnostics Diag, OrdnanceTrackEstimate Est, IrSeekerPhase Phase)> Trace) Run(
            IrSeekerSpec spec, OpticalEnvironment env, Vec3d sensor, Quatd q, double dt, double range, double pixelScale, DircmBeam[] beams, int flareStart, int flareEnd)
        {
            IrSeekerState state = default;
            var trace = new List<(int, IrSeekerDiagnostics, OrdnanceTrackEstimate, IrSeekerPhase)>();
            for (int t = 0; t < 26; t++)
            {
                bool on = t >= flareStart && t <= flareEnd;
                RadiantPrimitive[] scene = Scene(pixelScale, range, on, 4.0);
                _ = EvalTick(spec, ref state, scene, beams, env, sensor, default, q, t * dt, dt, out OrdnanceTrackEstimate est, out IrSeekerDiagnostics diag);
                trace.Add((t, diag, est, state.Phase));
            }

            return (state, trace);
        }

        var gated = Run(dual, env, sensor, identity, dt, range, pixelScale, noBeams, flareStart: 12, flareEnd: 14);
        for (int t = 0; t < 26; t++)
        {
            if (t < 2)
            {
                Assert.Equal(IrSeekerPhase.Searching, gated.Trace[t].Phase);
                continue;
            }

            if (t <= 11 || t >= 17)
            {
                Assert.True(gated.Trace[t].Phase == IrSeekerPhase.Locked, $"Dual-band gate should preserve or restore target lock outside the invalid-ratio flare overlap, tick {t} phase={gated.Trace[t].Phase} ctr=({gated.Trace[t].Diag.TargetCentroidU:F1},{gated.Trace[t].Diag.TargetCentroidV:F1}) ncc={gated.Trace[t].Diag.Ncc:F2}.");
                Assert.True(gated.Trace[t].Diag.Tone);
                Assert.InRange(gated.Trace[t].Diag.TargetCentroidU, 30.0, 34.0);
                Assert.InRange(gated.Trace[t].Diag.TargetCentroidV, 30.0, 34.0);
            }
            else if (gated.Trace[t].Phase == IrSeekerPhase.Locked || gated.Trace[t].Phase == IrSeekerPhase.Coasting)
            {
                // Once the strict invalid-ratio rejection applies, the target blob can be
                // temporarily invalid while the SWIR-rich flare bleeds into its 9x9 high-pass
                // support. Any tick that remains tracked must still be on the target, never the
                // flare or an invalid-ratio ring lobe.
                Assert.True(gated.Trace[t].Diag.Tone);
                Assert.InRange(gated.Trace[t].Diag.TargetCentroidU, 30.0, 34.0);
                Assert.InRange(gated.Trace[t].Diag.TargetCentroidV, 30.0, 34.0);
            }
        }

        // Before and after the overlap the tracked blob keeps the MWIR/SWIR target reference (~2.0).
        Assert.True(gated.Trace[11].Diag.SpectralRatio > 1.2 && gated.Trace[11].Diag.SpectralRatio < 3.2, $"Target spectral ratio should be ~2, got {gated.Trace[11].Diag.SpectralRatio:F2}.");
        Assert.InRange(gated.Trace[18].Diag.SpectralRatio, 1.2, 3.2);
        Assert.InRange(gated.Trace[21].Diag.SpectralRatio, 1.2, 3.2);
        Assert.Equal(0u, gated.State.Iir.CoastTriggerCount);
        Assert.Equal(1u, gated.State.Iir.BreakLockCount);
        bool anyTrack = false;
        for (int slot = 0; slot < IirBlobTrackSlots.Length; slot++)
        {
            anyTrack |= gated.State.Iir.Tracks[slot].Valid;
        }

        Assert.True(anyTrack, "MultiBlobPersistence should populate the fixed eight-slot point store.");
        Assert.InRange(gated.State.Iir.TargetTrackIndex, 0, 7);
        double gatedMinU = double.MaxValue;
        double gatedMaxU = double.MinValue;
        double gatedMinV = double.MaxValue;
        double gatedMaxV = double.MinValue;
        foreach (var item in gated.Trace)
        {
            if (item.Tick >= 2 && item.Diag.Tone && (item.Phase == IrSeekerPhase.Locked || item.Phase == IrSeekerPhase.Coasting))
            {
                gatedMinU = Math.Min(gatedMinU, item.Diag.TargetCentroidU);
                gatedMaxU = Math.Max(gatedMaxU, item.Diag.TargetCentroidU);
                gatedMinV = Math.Min(gatedMinV, item.Diag.TargetCentroidV);
                gatedMaxV = Math.Max(gatedMaxV, item.Diag.TargetCentroidV);
            }
        }

        Assert.True(gatedMaxU - gatedMinU < 1.2 && gatedMaxV - gatedMinV < 1.2, $"Gated centroid should stay on target across flare frames, U[{gatedMinU:F1},{gatedMaxU:F1}] V[{gatedMinV:F1},{gatedMaxV:F1}].");

        // Counterfactual: without DualBandSpectralGate the brighter SWIR-heavy flare at +4 px
        // wins the gated selection and pulls the tracked centroid several pixels off target.
        var ungated = Run(noDual, env, sensor, identity, dt, range, pixelScale, noBeams, flareStart: 12, flareEnd: 14);
        for (int t = 2; t < 12; t++)
        {
            Assert.Equal(IrSeekerPhase.Locked, ungated.Trace[t].Phase);
            Assert.InRange(ungated.Trace[t].Diag.TargetCentroidU, 30.0, 34.0);
            Assert.InRange(ungated.Trace[t].Diag.TargetCentroidV, 30.0, 34.0);
        }

        double capturedShift = 0.0;
        for (int t = 12; t <= 16; t++)
        {
            double shiftU = ungated.Trace[t].Diag.TargetCentroidU - 32.0;
            double shiftV = ungated.Trace[t].Diag.TargetCentroidV - 32.0;
            double shift = Math.Sqrt((shiftU * shiftU) + (shiftV * shiftV));
            if (shift > capturedShift)
            {
                capturedShift = shift;
            }
        }

        bool lostAfterCapture = false;
        for (int t = 12; t < 26; t++)
        {
            lostAfterCapture |= ungated.Trace[t].Phase != IrSeekerPhase.Locked || !ungated.Trace[t].Diag.Tone;
        }

        Assert.True(capturedShift >= 2.0, $"Without spectral gating the centroid should jump toward the +4 px flare; max shift={capturedShift:F2} px, centroids: {string.Join(",", System.Linq.Enumerable.Select(System.Linq.Enumerable.Range(12, 5), i => $"({ungated.Trace[i].Diag.TargetCentroidU:F1},{ungated.Trace[i].Diag.TargetCentroidV:F1})"))}.");
        Assert.True(lostAfterCapture || ungated.State.Iir.BreakLockCount > 0 || capturedShift >= 2.5, $"Ungated capture should perturb tracking; shift={capturedShift:F2} break={ungated.State.Iir.BreakLockCount} final={ungated.State.Phase}.");
    }

    [Fact]
    public void Gen4DircmHaloRadialProfileMatchesAnalyticAndSolarGlareIsFovGated()
    {
        OpticalEnvironment env = NightEnvironment();
        Vec3d sensor = new(0.0, 0.0, 5000.0);
        Quatd identity = new(0.0, 0.0, 0.0, 1.0);
        IrSeekerSpec spec = IrSeekerSpec.Default(IrSeekerKind.Gen4Iir) with { IirCapabilityFlags = IirCapabilityFlags.None };
        DircmBeam weak = MakeLaserBeam(new Vec3d(2000.0, 0.0, 5000.0), sensor, emitting: true, powerW: 0.05, divergenceRad: 0.01);
        Assert.True(DircmKernel.EvaluateReceiverLink(in weak, sensor, identity, in env, out DircmReceiverLink link));
        double expectedPeak = link.OnDomeIrradianceWm2[(int)SpectralBand.MwirCont] + link.OnDomeIrradianceWm2[(int)SpectralBand.MwirPlume];
        Assert.True(expectedPeak > 2e-5 && expectedPeak < 5e-4, $"Weak analytic halo peak should sit below E_sat and above read noise, peak={expectedPeak:E3}.");

        var rasterizer = new CpuIirRasterizer();
        var frame = new float[4096];
        float[] Render(DircmBeam[] beams, OpticalEnvironment renderEnv)
        {
            Gen4IirState prior = default;
            rasterizer.Rasterize(in spec, in prior, ReadOnlySpan<RadiantPrimitive>.Empty, beams, in renderEnv, sensor, default, identity, 0.5, 1.0 / 30.0, true, true, frame, out _, out _);
            return (float[])frame.Clone();
        }

        float[] baseline = Render(Array.Empty<DircmBeam>(), env);
        float[] lit = Render(new[] { weak }, env);
        var halo = new double[4096];
        for (int i = 0; i < halo.Length; i++)
        {
            halo[i] = lit[i] - baseline[i];
        }

        double Analytic(int x, int y)
        {
            double dx = x - 31.5;
            double dy = y - 31.5;
            double rSq = (dx * dx) + (dy * dy);
            double r0Sq = spec.VeilingGlareRadiusPx * spec.VeilingGlareRadiusPx;
            return expectedPeak * Math.Pow(1.0 + (rSq / r0Sq), -spec.VeilingGlareExponent);
        }

        static double Average(double[] values, int cx, int cy, int radius)
        {
            double sum = 0.0;
            int count = 0;
            for (int dy = -radius; dy <= radius; dy++)
            {
                for (int dx = -radius; dx <= radius; dx++)
                {
                    sum += values[((cy + dy) * 64) + (cx + dx)];
                    count++;
                }
            }

            return sum / count;
        }

        // The source projects to pixel centre 31.5; compare symmetric 2x2 central averages at
        // several radial shells against peak * (1 + r^2/r0^2)^(-alpha).
        foreach ((int cx, int cy, int rad) in new[] { (32, 32, 0), (39, 32, 0), (47, 32, 0), (39, 39, 0) })
        {
            double actual = Average(halo, cx, cy, rad);
            double expected = 0.0;
            int n = 0;
            for (int dy = -rad; dy <= rad; dy++)
            {
                for (int dx = -rad; dx <= rad; dx++)
                {
                    expected += Analytic(cx + dx, cy + dy);
                    n++;
                }
            }

            expected /= n;
            Assert.True(expected > 5e-6, $"Shell at ({cx},{cy}) should be above noise, expected={expected:E3}.");
            Assert.InRange(actual / expected, 0.82, 1.18);
        }

        Assert.True(Average(halo, 32, 32, 0) > Average(halo, 39, 32, 0) * 1.4);
        Assert.True(Average(halo, 39, 32, 0) > Average(halo, 47, 32, 0) * 1.4);

        // Diagnostic peak equals the causal physical link irradiance (never a stale cued field).
        Gen4IirState state = default;
        rasterizer.Rasterize(in spec, in state, ReadOnlySpan<RadiantPrimitive>.Empty, new[] { weak }, in env, sensor, default, identity, 0.5, 1.0 / 30.0, true, true, frame, out Gen4IirState next, out Gen4IirDiagnostics diag);
        Assert.Equal(expectedPeak, diag.VeilingGlarePeakWm2, 12);
        Assert.True(next.SaturationFraction < 0.01);
        Assert.False(diag.CoastBySaturation);

        // Dual-band regression: SWIR DIRCM energy belongs only to the separate spectral frame.
        // The main MWIR frame, peak diagnostic, saturation and AGC must match the non-dual run.
        IrSeekerSpec dualSpec = spec with { IirCapabilityFlags = IirCapabilityFlags.DualBandSpectralGate };
        DircmBeam dualBeam = MakeLaserBeam(new Vec3d(2000.0, 0.0, 5000.0), sensor, emitting: true, powerW: 0.05, divergenceRad: 0.01) with
        {
            EmissionBands = SpectralBandMask.MwirCont | SpectralBandMask.MwirPlume | SpectralBandMask.Swir,
        };
        Assert.True(DircmKernel.EvaluateReceiverLink(in dualBeam, sensor, identity, in env, out DircmReceiverLink dualLink));
        Assert.True(dualLink.OnDomeIrradianceWm2[(int)SpectralBand.Swir] > 1e-9);
        double dualMwirPeak = dualLink.OnDomeIrradianceWm2[(int)SpectralBand.MwirCont] + dualLink.OnDomeIrradianceWm2[(int)SpectralBand.MwirPlume];
        rasterizer.Rasterize(in spec, in state, ReadOnlySpan<RadiantPrimitive>.Empty, new[] { dualBeam }, in env, sensor, default, identity, 0.5, 1.0 / 30.0, true, true, frame, out _, out Gen4IirDiagnostics nonDualBeamDiag);
        float[] nonDualBeamFrame = (float[])frame.Clone();
        rasterizer.Rasterize(in dualSpec, in state, ReadOnlySpan<RadiantPrimitive>.Empty, new[] { dualBeam }, in env, sensor, default, identity, 0.5, 1.0 / 30.0, true, true, frame, out _, out Gen4IirDiagnostics dualBeamDiag);
        Assert.Equal(nonDualBeamFrame, frame);
        Assert.Equal(nonDualBeamDiag.VeilingGlarePeakWm2, dualBeamDiag.VeilingGlarePeakWm2, 12);
        Assert.Equal(dualMwirPeak, dualBeamDiag.VeilingGlarePeakWm2, 12);

        // Sun ahead inside the FOV produces a strong saturated radial halo; the same sun behind
        // the seeker or outside the 3.5 deg FOV contributes zero pixels.
        // Point the camera boresight at a sun that is ~17 deg above the horizon so solar
        // transmittance is nonzero and the disk lies well inside the 3.5 deg FPA FOV.
        double pitchRad = 0.30;
        Quatd sunQ = FrameRotation.BodyToWorld(0.0, pitchRad, 0.0);
        Vec3d boresightWorld = FrameRotation.Rotate(sunQ, new Vec3d(1.0, 0.0, 0.0));
        if (boresightWorld.Z < 0.0)
        {
            pitchRad = -pitchRad;
            sunQ = FrameRotation.BodyToWorld(0.0, pitchRad, 0.0);
            boresightWorld = FrameRotation.Rotate(sunQ, new Vec3d(1.0, 0.0, 0.0));
        }

        Assert.True(boresightWorld.Z > 0.2, $"Test sun must be above the horizon, z={boresightWorld.Z:F3}.");
        var sunAhead = new OpticalEnvironment
        {
            Atmosphere = new AtmosphereService(5000.0, ReadOnlySpan<WindKnot>.Empty),
            SunDirectionWorld = boresightWorld,
        };
        rasterizer.Rasterize(in spec, in state, ReadOnlySpan<RadiantPrimitive>.Empty, ReadOnlySpan<DircmBeam>.Empty, in sunAhead, sensor, default, sunQ, 0.5, 1.0 / 30.0, true, true, frame, out Gen4IirState sunState, out Gen4IirDiagnostics sunDiag);
        Assert.True(sunDiag.SunGlarePeakWm2 > 0.1, $"On-FOV sun should create a strong halo, peak={sunDiag.SunGlarePeakWm2:E3}.");
        Assert.Equal(0.0, sunDiag.VeilingGlarePeakWm2);
        Assert.True(sunDiag.SaturationFraction > 0.60, $"Default solar halo should saturate >60%, sat={sunDiag.SaturationFraction:F3}.");

        // Dual-band solar regression: a bright SWIR sun irradiance is stamped only into the
        // spectral frame and must not leak into the main MWIR frame or the MWIR solar peak.
        var sunDualEnv = new OpticalEnvironment
        {
            Atmosphere = new AtmosphereService(5000.0, ReadOnlySpan<WindKnot>.Empty),
            SunDirectionWorld = boresightWorld,
            SunSwirIrradianceWm2 = 5000.0,
        };
        rasterizer.Rasterize(in spec, in state, ReadOnlySpan<RadiantPrimitive>.Empty, ReadOnlySpan<DircmBeam>.Empty, in sunAhead, sensor, default, sunQ, 0.5, 1.0 / 30.0, true, true, frame, out _, out Gen4IirDiagnostics sunNonDualDiag);
        float[] sunNonDualFrame = (float[])frame.Clone();
        rasterizer.Rasterize(in dualSpec, in state, ReadOnlySpan<RadiantPrimitive>.Empty, ReadOnlySpan<DircmBeam>.Empty, in sunDualEnv, sensor, default, sunQ, 0.5, 1.0 / 30.0, true, true, frame, out _, out Gen4IirDiagnostics sunDualDiag);
        Assert.Equal(sunNonDualFrame, frame);
        Assert.Equal(sunNonDualDiag.SunGlarePeakWm2, sunDualDiag.SunGlarePeakWm2, 12);
        Assert.True(sunDualDiag.SunGlarePeakWm2 > 0.1);

        var sunOffAxis = new OpticalEnvironment
        {
            Atmosphere = new AtmosphereService(5000.0, ReadOnlySpan<WindKnot>.Empty),
            SunDirectionWorld = new Vec3d(boresightWorld.X, boresightWorld.Y + 0.25, boresightWorld.Z),
        };
        rasterizer.Rasterize(in spec, in state, ReadOnlySpan<RadiantPrimitive>.Empty, ReadOnlySpan<DircmBeam>.Empty, in sunOffAxis, sensor, default, sunQ, 0.5, 1.0 / 30.0, true, true, frame, out _, out Gen4IirDiagnostics offDiag);
        Assert.Equal(0.0, offDiag.SunGlarePeakWm2);
        Assert.Equal(0.0, offDiag.VeilingGlarePeakWm2);
        Assert.Equal(0.0, offDiag.SaturationFraction);

        rasterizer.Rasterize(in spec, in state, ReadOnlySpan<RadiantPrimitive>.Empty, ReadOnlySpan<DircmBeam>.Empty, in env, sensor, default, sunQ, 0.5, 1.0 / 30.0, true, true, frame, out _, out Gen4IirDiagnostics behindDiag);
        Assert.Equal(0.0, behindDiag.SunGlarePeakWm2);
        Assert.Equal(0.0, behindDiag.VeilingGlarePeakWm2);
    }

    [Fact]
    public void Gen4AgcCompressionTradesDimTargetSnrAgainstOffAxisGlareCounterfactual()
    {
        IrSeekerSpec baseSpec = IrSeekerSpec.Default(IrSeekerKind.Gen4Iir);
        OpticalEnvironment env = NightEnvironment();
        Vec3d sensor = new(0.0, 0.0, 5000.0);
        Quatd q = FrameRotation.BodyToWorld(Math.PI / 2.0, 0.0, 0.0);
        const double dt = 1.0 / 30.0;
        var profile = ThermalSourceProfile.DefaultAircraft with
        {
            PositionM = new Vec3d(5000.0, 0.0, 5000.0),
            VelocityMps = new Vec3d(0.85 * 320.0, 0.0, 0.0),
            BodyToWorld = q,
            Mach = 0.85,
            AfterburnerOn = false,
            ThrottleLin = 0.85,
        };
        var targetPrimitives = new RadiantPrimitive[128];
        int count = ThermalSignatureModel.EvaluatePrimitives(new ReadOnlySpan<ThermalSourceProfile>(in profile), sensor, targetPrimitives);
        var combined = new RadiantPrimitive[count + 1];
        Array.Copy(targetPrimitives, combined, count);
        double offPx = 15.0;
        double flareRange = 10000.0;
        // Bright off-axis additive flare: its PSF/veiling tail sits well outside the target's
        // 4 px track gate, but the raw FPA peak exceeds E_sat and triggers AGC compression.
        combined[count] = MakePrimitive(new Vec3d(flareRange, offPx * baseSpec.IfovRad * flareRange, 5000.0), 1.0, 2.0e7, opaque: false);
        var noBeams = Array.Empty<DircmBeam>();

        static (IrSeekerState State, Dictionary<int, IrSeekerDiagnostics> Diag) Run(
            IrSeekerSpec spec, RadiantPrimitive[] targetPrims, RadiantPrimitive[] combinedPrims, int targetCount, DircmBeam[] beams, OpticalEnvironment env, Vec3d sensor, Quatd q, double dt)
        {
            IrSeekerState state = default;
            var diags = new Dictionary<int, IrSeekerDiagnostics>();
            for (int t = 0; t < 22; t++)
            {
                RadiantPrimitive[] prims = t < 8 ? targetPrims.AsSpan(0, targetCount).ToArray() : combinedPrims;
                _ = EvalTick(spec, ref state, prims, beams, env, sensor, default, q, t * dt, dt, out _, out IrSeekerDiagnostics diag);
                diags[t] = diag;
            }

            return (state, diags);
        }

        var targetOnly = new RadiantPrimitive[count];
        Array.Copy(targetPrimitives, targetOnly, count);
        var agcOn = Run(baseSpec, targetOnly, combined, count, noBeams, env, sensor, q, dt);
        Assert.True(agcOn.State.Iir.BreakLockCount >= 1, $"AGC on: dim target should lose lock under strong off-axis glare; break={agcOn.State.Iir.BreakLockCount}, final={agcOn.State.Phase}.");
        Assert.True(agcOn.Diag[8].AgcActive && agcOn.Diag[8].AgcGainLin < 0.2, $"AGC must engage on bright off-axis peak, gain={agcOn.Diag[8].AgcGainLin:F4} active={agcOn.Diag[8].AgcActive}.");
        Assert.True(agcOn.Diag[8].FramePeakFluxWm2 > baseSpec.SaturationIrradianceWm2, $"Raw peak must exceed E_sat, peak={agcOn.Diag[8].FramePeakFluxWm2:E3}.");
        Assert.True(agcOn.Diag[8].SaturationFraction < 0.60, $"AGC compression keeps saturation below break threshold, sat={agcOn.Diag[8].SaturationFraction:F4}.");
        Assert.False(agcOn.Diag[8].InertialCoastBySaturation);
        bool lostDuringGlare = false;
        for (int t = 9; t <= 14; t++)
        {
            if (!agcOn.Diag[t].Tone)
            {
                lostDuringGlare = true;
            }
        }

        Assert.True(lostDuringGlare, "AGC on should drop the dim target while gain compresses it into read noise.");

        // Counterfactual: AGC disabled. The bright off-axis fraction clips (peak > E_sat) while
        // global saturation stays <60%, so the target stays locked and is not forced to coast.
        IrSeekerSpec agcOffSpec = baseSpec with { IirCapabilityFlags = baseSpec.IirCapabilityFlags & ~IirCapabilityFlags.AgcIntegrationControl };
        var agcOff = Run(agcOffSpec, targetOnly, combined, count, noBeams, env, sensor, q, dt);
        Assert.Equal(IrSeekerPhase.Locked, agcOff.State.Phase);
        Assert.True(agcOff.Diag[21].Tone, "AGC off: target should remain locked.");
        Assert.Equal(0u, agcOff.State.Iir.BreakLockCount);
        Assert.False(agcOff.Diag[8].AgcActive);
        Assert.Equal(1.0, agcOff.Diag[8].AgcGainLin);
        Assert.True(agcOff.Diag[8].FramePeakFluxWm2 > baseSpec.SaturationIrradianceWm2);
        Assert.True(agcOff.Diag[8].SaturationFraction > 0.0 && agcOff.Diag[8].SaturationFraction < 0.60, $"AGC off: only the bright flare pixels clip, sat={agcOff.Diag[8].SaturationFraction:F4}.");
        Assert.False(agcOff.Diag[8].InertialCoastBySaturation);
        Assert.True(agcOn.Diag[8].TargetCentroidU >= 25.0 && agcOn.Diag[8].TargetCentroidU <= 38.0);
        Assert.True(agcOff.Diag[8].TargetCentroidU >= 25.0 && agcOff.Diag[8].TargetCentroidU <= 38.0);
    }

    [Fact]
    public void Gen4CalibratedAcquisitionRangeBandsSeparateMilitaryAndAfterburningTail()
    {
        IrSeekerSpec spec = IrSeekerSpec.Default(IrSeekerKind.Gen4Iir);
        OpticalEnvironment env = NightEnvironment();
        Vec3d sensor = new(0.0, 0.0, 5000.0);
        Quatd q = FrameRotation.BodyToWorld(Math.PI / 2.0, 0.0, 0.0);
        const double dt = 1.0 / 30.0;
        var noBeams = Array.Empty<DircmBeam>();

        static bool LocksAt(IrSeekerSpec spec, OpticalEnvironment env, Vec3d sensor, Quatd q, double dt, DircmBeam[] beams, double rangeM, bool afterburner, out int lockTick, ulong noiseSeed = 0)
        {
            var profile = ThermalSourceProfile.DefaultAircraft with
            {
                PositionM = new Vec3d(rangeM, 0.0, 5000.0),
                VelocityMps = new Vec3d(0.90 * 320.0, 0.0, 0.0),
                BodyToWorld = q,
                Mach = 0.90,
                AfterburnerOn = afterburner,
                ThrottleLin = 1.0,
            };
            var raw = new RadiantPrimitive[512];
            int count = ThermalSignatureModel.EvaluatePrimitives(new ReadOnlySpan<ThermalSourceProfile>(in profile), sensor, raw);
            Array.Resize(ref raw, count);
            IrSeekerState state = default;
            lockTick = -1;
            for (int t = 0; t < 30; t++)
            {
                _ = EvalTick(spec, ref state, raw, beams, env, sensor, default, q, t * dt, dt, out _, out IrSeekerDiagnostics diag, noiseSeed: noiseSeed);
                if (state.Phase == IrSeekerPhase.Locked && diag.Tone && lockTick < 0)
                {
                    lockTick = t;
                }
            }

            return state.Phase == IrSeekerPhase.Locked && lockTick >= 0;
        }

        // The tail signature is fixed (DefaultAircraft, Mach 0.90, throttle 1.0, sensor at
        // 5 km night). Find the exact lock ceiling on the documented sweeps: MIL 4-12 km in
        // 25 m steps and AB 10-40 km in 50 m steps, for five independent noise seeds. The sweep
        // is scanned downward from the top of the full grid, so every grid point above the
        // returned ceiling has actually been evaluated and did not lock; no monotonicity of the
        // lock predicate is assumed.
        static (double MaxLockedM, int LockTick) FindCeiling(
            IrSeekerSpec spec, OpticalEnvironment env, Vec3d sensor, Quatd q, double dt, DircmBeam[] beams,
            double startM, double endM, double stepM, bool afterburner, ulong noiseSeed)
        {
            int steps = (int)Math.Round((endM - startM) / stepM);
            for (int i = steps; i >= 0; i--)
            {
                double rangeM = startM + (stepM * i);
                if (LocksAt(spec, env, sensor, q, dt, beams, rangeM, afterburner, out int lockTick, noiseSeed))
                {
                    return (rangeM, lockTick);
                }
            }

            throw new InvalidOperationException($"Seed {noiseSeed} did not lock anywhere on the {(afterburner ? "AB" : "MIL")} sweep {startM}-{endM} m.");
        }

        double milMin = double.MaxValue;
        double milMax = 0.0;
        double abMin = double.MaxValue;
        double abMax = 0.0;
        for (ulong noiseSeed = 0; noiseSeed <= 4; noiseSeed++)
        {
            (double milLocked, int milTick) = FindCeiling(spec, env, sensor, q, dt, noBeams, 4000.0, 12000.0, 25.0, afterburner: false, noiseSeed);
            (double abLocked, int abTick) = FindCeiling(spec, env, sensor, q, dt, noBeams, 10000.0, 40000.0, 50.0, afterburner: true, noiseSeed);
            Console.WriteLine($"GEN4_CALIBRATION_SEED seed={noiseSeed} milMaxLockedM={milLocked.ToString("F0", CultureInfo.InvariantCulture)} milLockTick={milTick} abMaxLockedM={abLocked.ToString("F0", CultureInfo.InvariantCulture)} abLockTick={abTick}");
            milMin = Math.Min(milMin, milLocked);
            milMax = Math.Max(milMax, milLocked);
            abMin = Math.Min(abMin, abLocked);
            abMax = Math.Max(abMax, abLocked);
            Assert.InRange(milLocked, 8000.0, 15000.0);
            Assert.InRange(abLocked, 15000.0, 25000.0);
            Assert.True(abLocked >= milLocked + 6000.0, $"Afterburner plume must extend acquisition by km; seed={noiseSeed} MIL={milLocked} AB={abLocked}.");
            Assert.False(LocksAt(spec, env, sensor, q, dt, noBeams, 16000.0, afterburner: false, out _, noiseSeed), $"MIL tail must not lock at 16 km (seed {noiseSeed}).");
            Assert.False(LocksAt(spec, env, sensor, q, dt, noBeams, 26000.0, afterburner: true, out _, noiseSeed), $"AB tail must not lock at 26 km (seed {noiseSeed}).");
        }

        Console.WriteLine($"GEN4_CALIBRATION_RANGE milMinLockedM={milMin.ToString("F0", CultureInfo.InvariantCulture)} milMaxLockedM={milMax.ToString("F0", CultureInfo.InvariantCulture)} abMinLockedM={abMin.ToString("F0", CultureInfo.InvariantCulture)} abMaxLockedM={abMax.ToString("F0", CultureInfo.InvariantCulture)}");
        Assert.True(abMin >= milMax + 6000.0, $"Afterburner band must stay well above the military band; MIL max={milMax} AB min={abMin}.");

        // Early-lock acquisition: at fixed in-band probe ranges, every noise seed must acquire
        // within six frames (the first two frames are Search/tentative), not merely at the
        // noise-sensitive range ceiling where the marginal frames can lock around tick 23-27.
        for (ulong noiseSeed = 0; noiseSeed <= 4; noiseSeed++)
        {
            Assert.True(LocksAt(spec, env, sensor, q, dt, noBeams, 8000.0, afterburner: false, out int milTick, noiseSeed), $"MIL tail must lock at 8.0 km (seed {noiseSeed}).");
            Assert.InRange(milTick, 0, 6);
            Assert.True(LocksAt(spec, env, sensor, q, dt, noBeams, 20000.0, afterburner: true, out int abTick, noiseSeed), $"AB tail must lock at 20 km (seed {noiseSeed}).");
            Assert.InRange(abTick, 0, 6);
            Console.WriteLine($"GEN4_EARLY_LOCK seed={noiseSeed} mil8000LockTick={milTick} ab20000LockTick={abTick}");
        }
    }

    [Fact]
    public void Gen4RasterizerWarmedZeroAllocationAndDeterministicFramesAndStateHash()
    {
        IrSeekerSpec spec = IrSeekerSpec.Default(IrSeekerKind.Gen4Iir);
        OpticalEnvironment env = NightEnvironment();
        Vec3d sensor = new(0.0, 0.0, 5000.0);
        var primitives = new[] { MakePrimitive(new Vec3d(1500.0, 0.0, 5000.0), 20.0, 1000.0) };

        static ulong Run(IrSeekerSpec spec, OpticalEnvironment env, Vec3d sensor, RadiantPrimitive[] primitives, int warm, int measure, out IrSeekerState finalState)
        {
            IrSeekerState state = default;
            var emptyBeams = ReadOnlySpan<DircmBeam>.Empty;
            Quatd identity = new(0.0, 0.0, 0.0, 1.0);
            double dt = 1.0 / 120.0;
            double time = 0.0;
            IrSeekerDiagnostics diag = default;
            var hashBytes = new List<byte>();
            for (int t = 0; t < warm + measure; t++)
            {
                _ = IrSeekerKernel.Evaluate(in spec, in state, primitives, emptyBeams, in env, sensor, default, identity, time, dt, out state, out _, out diag, iirRasterizer: null, digitalHybridGnc: true, imuInsActive: true, noiseSeed: 0, cadencePhaseTicks: 0);
                time += dt;
                if (t >= warm && t < warm + 8)
                {
                    using var ms = new MemoryStream();
                    using (var writer = new BinaryWriter(ms, System.Text.Encoding.UTF8, leaveOpen: true))
                    {
                        IrSeekerKernel.WriteStateHash(in state, writer);
                    }

                    hashBytes.AddRange(ms.ToArray());
                }
            }

            finalState = state;
            ulong checksum = 0;
            for (int i = 0; i < hashBytes.Count; i++)
            {
                checksum = (checksum * 1099511628211UL) ^ hashBytes[i];
            }

            return checksum ^ (ulong)hashBytes.Count;
        }

        ulong a = Run(spec, env, sensor, primitives, warm: 80, measure: 120, out IrSeekerState stateA);
        ulong b = Run(spec, env, sensor, primitives, warm: 80, measure: 120, out IrSeekerState stateB);
        Assert.Equal(a, b);
        Assert.True(stateA.Iir.Initialized);
        Assert.True(stateA.Iir.FrameCount >= 40);
        Assert.True(stateA.Phase is IrSeekerPhase.Searching or IrSeekerPhase.Locked);
        Assert.Equal(stateA.Iir.BreakLockCount, stateB.Iir.BreakLockCount);

        // Direct rasterizer allocation/zero-Gen0 check over 100 warm frames of a resolved target.
        var rasterizer = new CpuIirRasterizer();
        var output = new float[4096];
        Gen4IirState prior = default;
        OpticalEnvironment directEnv = env;
        double dtDirect = 1.0 / 30.0;
        for (int t = 0; t < 40; t++)
        {
            rasterizer.Rasterize(in spec, in prior, primitives, ReadOnlySpan<DircmBeam>.Empty, in directEnv, sensor, default, new Quatd(0.0, 0.0, 0.0, 1.0), t * dtDirect, dtDirect, true, true, output, out prior, out _);
        }

        long allocBefore = GC.GetAllocatedBytesForCurrentThread();
        int gen0Before = GC.CollectionCount(0);
        for (int t = 40; t < 1040; t++)
        {
            rasterizer.Rasterize(in spec, in prior, primitives, ReadOnlySpan<DircmBeam>.Empty, in directEnv, sensor, default, new Quatd(0.0, 0.0, 0.0, 1.0), t * dtDirect, dtDirect, true, true, output, out prior, out _);
        }

        long directAllocated = GC.GetAllocatedBytesForCurrentThread() - allocBefore;
        int directGen0 = GC.CollectionCount(0) - gen0Before;
        Assert.Equal(0L, directAllocated);
        Assert.Equal(0, directGen0);
        float max = 0.0f;
        double sum = 0.0;
        for (int i = 0; i < output.Length; i++)
        {
            Assert.True(float.IsFinite(output[i]) && output[i] >= 0.0f && output[i] <= (float)spec.SaturationIrradianceWm2 + 1e-9f);
            max = Math.Max(max, output[i]);
            sum += output[i];
        }

        Assert.True(max > 1e-5f, $"Resolved target should produce a strong frame, max={max:E3} sum={sum:E3}.");
        Assert.True(prior.Initialized && prior.FrameCount >= 1040 && prior.LastDiameterPx > 3.5);
        Assert.True(prior.TemplateValid);

        // Twin direct-rasterizer frame SHA-256 and serialized state hash must be bit-identical.
        static (string FrameSha256, byte[] StateHash, Gen4IirState Final) TwinFrames(in IrSeekerSpec spec, OpticalEnvironment env, Vec3d sensor, RadiantPrimitive[] primitives, int count)
        {
            var twinRaster = new CpuIirRasterizer();
            var frameOut = new float[4096];
            Gen4IirState twinState = default;
            using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            for (int t = 0; t < count; t++)
            {
                twinRaster.Rasterize(in spec, in twinState, primitives, ReadOnlySpan<DircmBeam>.Empty, in env, sensor, default, new Quatd(0.0, 0.0, 0.0, 1.0), t * (1.0 / 30.0), 1.0 / 30.0, true, true, frameOut, out twinState, out _);
                hasher.AppendData(MemoryMarshal.AsBytes(frameOut.AsSpan()));
            }

            using var ms = new MemoryStream();
            using (var writer = new BinaryWriter(ms, System.Text.Encoding.UTF8, leaveOpen: true))
            {
                Gen4IirKernel.WriteStateHash(in twinState, writer);
            }

            return (Convert.ToHexString(hasher.GetHashAndReset()), ms.ToArray(), twinState);
        }

        var twinA = TwinFrames(in spec, env, sensor, primitives, 160);
        var twinB = TwinFrames(in spec, env, sensor, primitives, 160);
        Assert.Equal(twinA.FrameSha256, twinB.FrameSha256);
        Assert.Equal(twinA.StateHash, twinB.StateHash);
        Assert.Equal(twinA.Final, twinB.Final);
        Assert.True(twinA.StateHash.Length > 500, "Serialized Gen4 state hash must cover template, tracks and RNG state.");
    }

    [Fact]
    public void Gen4RasterizerStageCountsEnergyOcclusionAndAdditiveZSemantics()
    {
        OpticalEnvironment env = NightEnvironment();
        Vec3d sensor = new(0.0, 0.0, 5000.0);
        Quatd identity = new(0.0, 0.0, 0.0, 1.0);
        IrSeekerSpec spec = IrSeekerSpec.Default(IrSeekerKind.Gen4Iir) with { IirCapabilityFlags = IirCapabilityFlags.None };
        var rasterizer = new CpuIirRasterizer();
        var frame = new float[4096];

        float[] Render(RadiantPrimitive[] primitives)
        {
            Gen4IirState prior = default;
            rasterizer.Rasterize(in spec, in prior, primitives, ReadOnlySpan<DircmBeam>.Empty, in env, sensor, default, identity, 0.5, 1.0 / 30.0, true, true, frame, out _, out _);
            var copy = new float[4096];
            Array.Copy(frame, copy, 4096);
            return copy;
        }

        // Point-source unresolved energy conservation: total frame delta equals tau * I / R^2.
        RadiantPrimitive point = MakePrimitive(new Vec3d(5000.0, 0.0, 5000.0), 1.0, 10000.0, opaque: false);
        float[] background = Render(Array.Empty<RadiantPrimitive>());
        float[] withPoint = Render(new[] { point });
        double deltaSum = 0.0;
        for (int i = 0; i < 4096; i++)
        {
            deltaSum += withPoint[i] - background[i];
        }

        var request = new OpticalPathRequest
        {
            FromM = sensor,
            ToM = point.PositionM,
            Bands = SpectralBandMask.MwirCont,
            Target = point,
            IfovRad = spec.IfovRad,
        };
        OpticalPathResult pointPath = OpticalPathIntegrator.Evaluate(in env, in request);
        Assert.False(pointPath.Occluded);
        double expectedEnergy = pointPath.GetTransmittanceLin(SpectralBand.MwirCont) * 10000.0 / (5000.0 * 5000.0);
        Assert.True(expectedEnergy > 2.5e-4, $"Expected energy {expectedEnergy:E3}.");
        Assert.InRange(deltaSum / expectedEnergy, 0.95, 1.05);

        // Stage/query budget: 16 coarse background rays plus one clustered path per range group.
        var multi = new[]
        {
            MakePrimitive(new Vec3d(1000.0, 0.0, 5000.0), 20.0, 10.0),
            MakePrimitive(new Vec3d(1000.0, 1.0, 5000.0), 20.0, 10.0),
            MakePrimitive(new Vec3d(2000.0, 0.0, 5000.0), 20.0, 10.0),
        };
        _ = Render(multi);
        Gen4IirState probeState = default;
        rasterizer.Rasterize(in spec, in probeState, multi, ReadOnlySpan<DircmBeam>.Empty, in env, sensor, default, identity, 0.6, 1.0 / 30.0, true, true, frame, out probeState, out Gen4IirDiagnostics groupDiag);
        Assert.Equal(16, groupDiag.BackgroundRayCount);
        Assert.Equal(2, groupDiag.ClusterPathQueryCount);
        Assert.True(groupDiag.ClusterPathQueryCount < 16 + 8, "Per-primitive path tracing would exceed the clustered budget.");

        // Resolved occlusion: a near opaque solid wins over a brighter far solid and blocks a far additive emitter.
        var nearOnly = new[] { MakePrimitive(new Vec3d(1000.0, 0.0, 5000.0), 20.0, 100.0) };
        var farOpaque = MakePrimitive(new Vec3d(2000.0, 0.0, 5000.0), 200.0, 10000.0);
        var farAdditive = MakePrimitive(new Vec3d(2000.0, 0.0, 5000.0), 0.1, 20000.0, opaque: false);
        var frontAdditive = MakePrimitive(new Vec3d(500.0, 0.0, 5000.0), 0.01, 200.0, opaque: false);
        float[] nearFrame = Render(nearOnly);
        float[] nearPlusFarOpaque = Render(new[] { nearOnly[0], farOpaque });
        float[] nearPlusFarAdditive = Render(new[] { nearOnly[0], farAdditive });
        float[] nearPlusFrontAdditive = Render(new[] { nearOnly[0], frontAdditive });
        int center = (32 * 64) + 32;
        double nearValue = nearFrame[center];
        double nearValueBefore = nearFrame[center];
        Assert.True(nearValue > 1.0e-6, $"Near resolved target should be visible, value={nearValue:E3} (raw {nearValueBefore:E3}).");
        Assert.InRange(nearPlusFarOpaque[center] - nearValue, -5e-7, 5e-7);
        Assert.InRange(nearPlusFarAdditive[center] - nearValue, -5e-7, 5e-7);
        Assert.InRange(nearPlusFrontAdditive[center] - nearValue, 5e-5, 5e-4);

        // Occupancy proves the far opaque emitter was brighter and was only hidden by depth testing.
        float[] farOnly = Render(new[] { farOpaque });
        Assert.True(farOnly[center] > nearValue * 4.0, $"Far-only radiance {farOnly[center]:E3} should dominate near {nearValue:E3}.");
    }

    [Fact]
    public void Gen4ClosedLoopInterceptsAfterburningFlaringTargetAndSnapshotParityHolds()
    {
        SimDefSet assets = LoadClosedLoopAssets();
        ClosedLoopFlight baseline = RunClosedLoopFlight(assets, afterburning: true, maxSteps: 1200);
        Console.WriteLine($"GEN4_INTERCEPT baseline {Describe(baseline)}");
        Assert.True(baseline.TargetDestroyed, $"Gen4 baseline should intercept an AB target. {Describe(baseline)}");
        Assert.True(baseline.SawFuzeTriggered, $"Gen4 baseline must emit a proximity fuze. {Describe(baseline)}");
        Assert.True(baseline.EverLocked && baseline.EverTone, $"Gen4 baseline must lock and tone. {Describe(baseline)}");
        Assert.True(baseline.MinSweptCpaM <= ProximityRadiusM, $"Gen4 swept CPA inside warhead radius. {Describe(baseline)}");
        Assert.True(baseline.EverOpticalTgo && baseline.EverOpticalClosure, $"Gen4 AB intercept must publish optical t_go and INS/optical closure provenance. {Describe(baseline)}");

        ClosedLoopFlight flaring = RunClosedLoopFlight(
            assets,
            afterburning: true,
            maxSteps: 1200,
            flareKey: SpectralFlareKey,
            flareCount: 4,
            flareTriggerRangeM: 700.0,
            ejectionY: 35.0,
            releaseSpanS: 0.06);
        Assert.Equal(4, flaring.FlaresDispensed);
        Console.WriteLine($"GEN4_INTERCEPT abFlaring {Describe(flaring)}");
        Assert.True(flaring.EverTone && flaring.EverLocked, $"Gen4 flaring run must acquire. {Describe(flaring)}");
        Assert.True(flaring.TargetDestroyed, $"Gen4 must survive the spectral salvo and destroy the target. {Describe(flaring)}");
        Assert.True(flaring.MinSweptCpaM <= ProximityRadiusM, $"Gen4 flaring swept CPA inside warhead radius. {Describe(flaring)}");
        Assert.True(flaring.EverOpticalTgo && flaring.EverOpticalClosure, $"Gen4 AB flaring intercept must publish optical t_go and INS/optical closure provenance. {Describe(flaring)}");

        // Discriminating MIL intercept: slower lateral ejection (20 m/s, 0.08 s train) keeps the
        // four blooming SpectralFlareKey additive emitters inside the 4 px correlation gate while
        // they overlap the small dry-target silhouette. The salvo pulls NCC below 0.65 and aborts
        // the resolved gate; live ImuIns inertial coast bridges the bloom, reacquires the clean
        // silhouette and still destroys the target. Ejection/trigger values were swept for a
        // counterfactual gap: removing InsTerminalCoast breaks lock and misses the target.
        ClosedLoopFlight militaryFlare = RunClosedLoopFlight(
            assets,
            afterburning: false,
            maxSteps: 1200,
            flareKey: SpectralFlareKey,
            flareCount: 4,
            flareTriggerRangeM: 600.0,
            ejectionY: 20.0,
            releaseSpanS: 0.08);
        Assert.Equal(4, militaryFlare.FlaresDispensed);
        Console.WriteLine($"GEN4_INTERCEPT milFlaring {Describe(militaryFlare)}");
        Assert.True(militaryFlare.EverTone && militaryFlare.EverLocked, $"Gen4 MIL salvo run must acquire. {Describe(militaryFlare)}");
        Assert.True(militaryFlare.EverNccCoast && !militaryFlare.EverSaturationCoast, $"MIL flare salvo must force an NCC coast, not a saturation coast. {Describe(militaryFlare)}");
        Assert.True(militaryFlare.EverGimbalSlaving && militaryFlare.MaxCoastTriggerCount >= 1, $"MIL flare coast must slave the gimbal to live INS. {Describe(militaryFlare)}");
        Assert.Equal(0, militaryFlare.MaxBreakLockCount);
        Assert.Equal(IrSeekerPhase.Locked, militaryFlare.FinalPhase);
        Assert.True(militaryFlare.FinalTone, $"Gen4 MIL salvo run must reacquire and tone after coasting. {Describe(militaryFlare)}");
        Assert.True(militaryFlare.EverOpticalTgo && militaryFlare.EverOpticalClosure, $"Gen4 MIL salvo intercept must publish optical t_go and INS/optical closure provenance. {Describe(militaryFlare)}");
        Assert.True(militaryFlare.TargetDestroyed && militaryFlare.SawFuzeTriggered, $"Gen4 must survive the overlapping MIL spectral salvo and destroy the target. {Describe(militaryFlare)}");
        Assert.True(militaryFlare.MinSweptCpaM <= ProximityRadiusM, $"Gen4 MIL salvo swept CPA inside warhead radius. {Describe(militaryFlare)}");

        // Counterfactual: same MIL target and salvo, only InsTerminalCoast removed. NCC loss breaks
        // lock immediately, the seeker never reacquires and the intercept fails.
        const string noCoastSpec = "\n  iir_capabilities: [local_background_filter, agc_integration_control, silhouette_ncc, optical_expansion_tgo]";
        SimDefSet noCoastAssets = LoadClosedLoopAssets(extraSeekerYaml: noCoastSpec);
        ClosedLoopFlight noCoast = RunClosedLoopFlight(
            noCoastAssets,
            afterburning: false,
            maxSteps: 1200,
            flareKey: SpectralFlareKey,
            flareCount: 4,
            flareTriggerRangeM: 600.0,
            ejectionY: 20.0,
            releaseSpanS: 0.08);
        Assert.Equal(4, noCoast.FlaresDispensed);
        Console.WriteLine($"GEN4_INTERCEPT noCoastCounterfactual {Describe(noCoast)}");
        Assert.False(noCoast.EverCoasting, $"No-coast counterfactual must never enter inertial coast. {Describe(noCoast)}");
        Assert.Equal(0, noCoast.MaxCoastTriggerCount);
        Assert.True(noCoast.MaxBreakLockCount >= 1 && noCoast.EverLost, $"No-coast counterfactual must break lock on the flare-corrupted frame. {Describe(noCoast)}");
        Assert.False(noCoast.FinalTone, $"No-coast counterfactual must end without tone. {Describe(noCoast)}");
        Assert.False(noCoast.TargetDestroyed || noCoast.SawFuzeTriggered, $"No-coast counterfactual must fail the intercept. {Describe(noCoast)}");
        Assert.True(noCoast.MinSweptCpaM > ProximityRadiusM, $"No-coast counterfactual must miss outside warhead radius. {Describe(noCoast)}");
    }

    [Fact]
    public void Gen4SpecCapabilitiesDefaultsValidationAndSection27RoundTrip()
    {
        Assert.Equal(4, (int)IrSeekerKind.Gen4Iir);
        Assert.Equal(6, (int)IrSeekerMode.ImagingFpa);
        Assert.Equal((ushort)0, (ushort)IirCapabilityFlags.None);
        Assert.Equal((ushort)1, (ushort)IirCapabilityFlags.LocalBackgroundFilter);
        Assert.Equal((ushort)2, (ushort)IirCapabilityFlags.AgcIntegrationControl);
        Assert.Equal((ushort)4, (ushort)IirCapabilityFlags.SilhouetteNcc);
        Assert.Equal((ushort)8, (ushort)IirCapabilityFlags.MultiBlobPersistence);
        Assert.Equal((ushort)16, (ushort)IirCapabilityFlags.OpticalExpansionTgo);
        Assert.Equal((ushort)32, (ushort)IirCapabilityFlags.InsTerminalCoast);
        Assert.Equal((ushort)64, (ushort)IirCapabilityFlags.DualBandSpectralGate);
        Assert.Equal((ushort)127, (ushort)IirCapabilityFlags.DefinedMask);
        Assert.Equal(
            IirCapabilityFlags.LocalBackgroundFilter | IirCapabilityFlags.AgcIntegrationControl,
            IirCapabilityPresets.EarlyContrastAgm65D);
        Assert.Equal(
            IirCapabilityFlags.LocalBackgroundFilter | IirCapabilityFlags.AgcIntegrationControl |
            IirCapabilityFlags.SilhouetteNcc | IirCapabilityFlags.OpticalExpansionTgo |
            IirCapabilityFlags.InsTerminalCoast,
            IirCapabilityPresets.ModernWvrIir);
        Assert.Equal(IirCapabilityFlags.DefinedMask, IirCapabilityPresets.AdvancedMultiBlobDualBand);
        Assert.Equal(IirCapabilityPresets.ModernWvrIir, IrSeekerSpec.ModernWvrCapabilities);
        Assert.Equal(IirCapabilityPresets.EarlyContrastAgm65D, IrSeekerSpec.EarlyContrastCapabilities);
        Assert.Equal(IirCapabilityPresets.AdvancedMultiBlobDualBand, IrSeekerSpec.AdvancedMultiBlobCapabilities);

        IrSeekerSpec defaults = IrSeekerSpec.Default(IrSeekerKind.Gen4Iir);
        Assert.Equal(IrSeekerMode.ImagingFpa, defaults.PreferredMode);
        Assert.Equal(IirCapabilityPresets.ModernWvrIir, defaults.IirCapabilityFlags);
        Assert.Equal(30.0, defaults.FpaUpdateHz);
        Assert.Equal(1.0e-3, defaults.SaturationIrradianceWm2);
        Assert.Equal(0.65, defaults.NccBreakThreshold);
        Assert.Equal(0.20, defaults.NccAdaptAlpha);
        Assert.Equal(8.0, defaults.VeilingGlareRadiusPx);
        Assert.Equal(0.75, defaults.VeilingGlareExponent);
        Assert.Equal(0.80, defaults.AgcHeadroomRatio);
        Assert.Equal(2.4e-8, defaults.NoiseEquivalentIrradianceWm2);
        Assert.Equal(1.0e-9, defaults.MwirBlipNoiseCoefficientWm2);
        Assert.Equal(1.0e-8, defaults.SwirBlipNoiseCoefficientWm2);
        Assert.Equal(2.0 * defaults.FieldOfViewRad / 64.0, defaults.IfovRad, 15);
        defaults.Validate();

        // Legacy generations stay neutral on every additive IIR field.
        foreach (IrSeekerKind kind in new[] { IrSeekerKind.Gen1Reticle, IrSeekerKind.Gen2Rosette, IrSeekerKind.Gen3TwoColor })
        {
            IrSeekerSpec legacy = IrSeekerSpec.Default(kind);
            Assert.Equal(IirCapabilityFlags.None, legacy.IirCapabilityFlags);
            Assert.Equal(0.0, legacy.FpaUpdateHz);
            Assert.False(legacy.HasNonDefaultIirFields);
            legacy.Validate();
        }

        // Additive non-default IIR knobs on a legacy kind are rejected outside the Gen4 contract.
        Assert.Throws<ArgumentOutOfRangeException>(() => (IrSeekerSpec.Default(IrSeekerKind.Gen2Rosette) with { FpaUpdateHz = 30.0 }).Validate());
        IrSeekerSpec completeLegacyOverride = IrSeekerSpec.Default(IrSeekerKind.Gen2Rosette) with
        {
            IirCapabilityFlags = IirCapabilityPresets.ModernWvrIir,
            FpaUpdateHz = 45.0,
            SaturationIrradianceWm2 = 0.002,
            NccBreakThreshold = 0.72,
            NccAdaptAlpha = 0.15,
            VeilingGlareRadiusPx = 6.5,
            VeilingGlareExponent = 1.25,
            AgcHeadroomRatio = 0.65,
        };
        Assert.True(completeLegacyOverride.HasNonDefaultIirFields);
        Assert.Throws<ArgumentOutOfRangeException>(() => completeLegacyOverride.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => (defaults with { IirCapabilityFlags = (IirCapabilityFlags)0x8000 }).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => (defaults with { FpaUpdateHz = 25.0 }).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => (defaults with { SaturationIrradianceWm2 = 0.0 }).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => (defaults with { NccBreakThreshold = 1.1 }).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => (defaults with { NccAdaptAlpha = 0.0 }).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => (defaults with { VeilingGlareRadiusPx = 65.0 }).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => (defaults with { VeilingGlareExponent = 0.0 }).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => (defaults with { AgcHeadroomRatio = 1.01 }).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => (defaults with { IfovRad = defaults.IfovRad * 1.01 }).Validate());

        byte[] defaultPack = ConfigBaker.Bake(BuildGen4MissileYaml());
        int defaultPayload = FindSectionPayloadOffset(defaultPack, 27);
        Assert.True(defaultPayload > 0);
        int defaultSectionStart = defaultPayload - SimDef.SectionHeaderSize;
        Assert.Equal(60u, BinaryPrimitives.ReadUInt32LittleEndian(defaultPack.AsSpan(defaultSectionStart + 8, 4)));
        Assert.Equal((ushort)IirCapabilityPresets.ModernWvrIir, BinaryPrimitives.ReadUInt16LittleEndian(defaultPack.AsSpan(defaultPayload, 2)));
        Assert.Equal((ushort)0, BinaryPrimitives.ReadUInt16LittleEndian(defaultPack.AsSpan(defaultPayload + 2, 2)));
        Assert.Equal(30.0, BinaryPrimitives.ReadDoubleLittleEndian(defaultPack.AsSpan(defaultPayload + 4, 8)));
        Assert.Equal(1.0e-3, BinaryPrimitives.ReadDoubleLittleEndian(defaultPack.AsSpan(defaultPayload + 12, 8)));
        Assert.Equal(0.65, BinaryPrimitives.ReadDoubleLittleEndian(defaultPack.AsSpan(defaultPayload + 20, 8)));
        Assert.Equal(0.20, BinaryPrimitives.ReadDoubleLittleEndian(defaultPack.AsSpan(defaultPayload + 28, 8)));
        Assert.Equal(8.0, BinaryPrimitives.ReadDoubleLittleEndian(defaultPack.AsSpan(defaultPayload + 36, 8)));
        Assert.Equal(0.75, BinaryPrimitives.ReadDoubleLittleEndian(defaultPack.AsSpan(defaultPayload + 44, 8)));
        Assert.Equal(0.80, BinaryPrimitives.ReadDoubleLittleEndian(defaultPack.AsSpan(defaultPayload + 52, 8)));
        Assert.Equal(defaultPack, ConfigBaker.Bake(BuildGen4MissileYaml()));
        SimDefSet defaultAssets = SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>> { ["missile.simdef"] = defaultPack });
        IrSeekerSpec loaded = defaultAssets.Ordnances["missile.simdef"].IrSeeker!;
        Assert.Equal(IirCapabilityPresets.ModernWvrIir, loaded.IirCapabilityFlags);
        Assert.Equal(30.0, loaded.FpaUpdateHz);
        Assert.Equal(defaults.SaturationIrradianceWm2, loaded.SaturationIrradianceWm2);
        Assert.Equal(defaults.NccBreakThreshold, loaded.NccBreakThreshold);
        Assert.Equal(defaults.NccAdaptAlpha, loaded.NccAdaptAlpha);
        Assert.Equal(defaults.VeilingGlareRadiusPx, loaded.VeilingGlareRadiusPx);
        Assert.Equal(defaults.VeilingGlareExponent, loaded.VeilingGlareExponent);
        Assert.Equal(defaults.AgcHeadroomRatio, loaded.AgcHeadroomRatio);

        // Custom preset/knob YAML round-trips through section 27 bit-exactly.
        const string customSeeker = "\n  capability_preset: advanced_multi_blob_dual_band\n  fpa_update_hz: 45.0\n  saturation_irradiance_wm2: 0.002\n  ncc_break_threshold: 0.72\n  ncc_adapt_alpha: 0.15\n  veiling_glare_radius_px: 6.5\n  veiling_glare_exponent: 1.25\n  agc_headroom_ratio: 0.65";
        string customYaml = BuildGen4MissileYaml(extraSeekerYaml: customSeeker);
        byte[] customPack = ConfigBaker.Bake(customYaml);
        SimDefSet customAssets = SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>> { ["missile.simdef"] = customPack });
        IrSeekerSpec custom = customAssets.Ordnances["missile.simdef"].IrSeeker!;
        Assert.Equal(IirCapabilityPresets.AdvancedMultiBlobDualBand, custom.IirCapabilityFlags);
        Assert.Equal(45.0, custom.FpaUpdateHz);
        Assert.Equal(0.002, custom.SaturationIrradianceWm2);
        Assert.Equal(0.72, custom.NccBreakThreshold);
        Assert.Equal(0.15, custom.NccAdaptAlpha);
        Assert.Equal(6.5, custom.VeilingGlareRadiusPx);
        Assert.Equal(1.25, custom.VeilingGlareExponent);
        Assert.Equal(0.65, custom.AgcHeadroomRatio);
        Assert.Equal(customPack, ConfigBaker.Bake(customYaml));
        int customPayload = FindSectionPayloadOffset(customPack, 27);
        Assert.Equal((ushort)IirCapabilityPresets.AdvancedMultiBlobDualBand, BinaryPrimitives.ReadUInt16LittleEndian(customPack.AsSpan(customPayload, 2)));
        Assert.Equal(45.0, BinaryPrimitives.ReadDoubleLittleEndian(customPack.AsSpan(customPayload + 4, 8)));
        Assert.Equal(0.65, BinaryPrimitives.ReadDoubleLittleEndian(customPack.AsSpan(customPayload + 52, 8)));

        // Explicit capability list, including the neutral "none" form.
        const string listSeeker = "\n  iir_capabilities: [local_background_filter, silhouette_ncc, optical_expansion_tgo, ins_terminal_coast]";
        SimDefSet listAssets = SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>>
        {
            ["missile.simdef"] = ConfigBaker.Bake(BuildGen4MissileYaml(extraSeekerYaml: listSeeker)),
        });
        Assert.Equal(
            IirCapabilityFlags.LocalBackgroundFilter | IirCapabilityFlags.SilhouetteNcc |
            IirCapabilityFlags.OpticalExpansionTgo | IirCapabilityFlags.InsTerminalCoast,
            listAssets.Ordnances["missile.simdef"].IrSeeker!.IirCapabilityFlags);
        SimDefSet noneAssets = SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>>
        {
            ["missile.simdef"] = ConfigBaker.Bake(BuildGen4MissileYaml(extraSeekerYaml: "\n  iir_capabilities: [none]")),
        });
        Assert.Equal(IirCapabilityFlags.None, noneAssets.Ordnances["missile.simdef"].IrSeeker!.IirCapabilityFlags);

        // Legacy Gen1-3 packs never grow section 27 and keep their legacy neutral IIR fields.
        string legacyYaml = BuildGen4MissileYaml().Replace(
            "kind: gen4_iir\n  capability_preset: modern_wvr_iir",
            "kind: gen2_rosette",
            StringComparison.Ordinal);
        byte[] legacyPack = ConfigBaker.Bake(legacyYaml);
        Assert.Equal(-1, FindSectionPayloadOffset(legacyPack, 27));
        Assert.True(FindSectionPayloadOffset(legacyPack, 24) > 0);
        IrSeekerSpec legacySpec = SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>> { ["missile.simdef"] = legacyPack }).Ordnances["missile.simdef"].IrSeeker!;
        Assert.Equal(IrSeekerKind.Gen2Rosette, legacySpec.Kind);
        Assert.Equal(IirCapabilityFlags.None, legacySpec.IirCapabilityFlags);
        Assert.Equal(0.0, legacySpec.FpaUpdateHz);
        Assert.Equal(legacyPack, ConfigBaker.Bake(legacyYaml));

        // YAML rejection paths.
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(BuildGen4MissileYaml(extraSeekerYaml: "\n  iir_capabilities: [local_background_filter, warp_magic]")));
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(BuildGen4MissileYaml(extraSeekerYaml: "\n  capability_preset: early_contrast\n  iir_capabilities: [silhouette_ncc]")));
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(BuildGen4MissileYaml(extraSeekerYaml: "\n  capability_preset: warp_magic")));
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(BuildGen4MissileYaml(extraSeekerYaml: "\n  iir_capabilities: [warp_magic]")));
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(BuildGen4MissileYaml(extraSeekerYaml: "\n  iir_capabilities: [none, silhouette_ncc]")));
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(BuildGen4MissileYaml(extraSeekerYaml: "\n  fpa_update_hz: 25.0")));
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(BuildGen4MissileYaml(extraSeekerYaml: "\n  ncc_break_threshold: 1.5")));
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(BuildGen4MissileYaml(extraSeekerYaml: "\n  agc_headroom_ratio: 0.0")));
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(BuildGen4MissileYaml(extraSeekerYaml: "\n  field_of_view_rad: 0.04\n  ifov_rad: 0.001")));
        string completeLegacySeeker = "\n  iir_capabilities: [local_background_filter, agc_integration_control, silhouette_ncc, optical_expansion_tgo, ins_terminal_coast]\n  fpa_update_hz: 45.0\n  saturation_irradiance_wm2: 0.002\n  ncc_break_threshold: 0.72\n  ncc_adapt_alpha: 0.15\n  veiling_glare_radius_px: 6.5\n  veiling_glare_exponent: 1.25\n  agc_headroom_ratio: 0.65";
        string completeLegacyYaml = BuildGen4MissileYaml(extraSeekerYaml: completeLegacySeeker).Replace("kind: gen4_iir", "kind: gen2_rosette", StringComparison.Ordinal);
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(completeLegacyYaml));
        Assert.Throws<InvalidDataException>(() => IirSeekerPersistence.Read(new byte[59], IrSeekerSpec.Default(IrSeekerKind.Gen4Iir)));

        // Binary section-27 corruption is rejected by the loader.
        byte[] badReserved = (byte[])customPack.Clone();
        BinaryPrimitives.WriteUInt16LittleEndian(badReserved.AsSpan(customPayload + 2, 2), 1);
        Assert.Throws<InvalidDataException>(() => SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>> { ["missile.simdef"] = badReserved }));
        byte[] badFlags = (byte[])customPack.Clone();
        BinaryPrimitives.WriteUInt16LittleEndian(badFlags.AsSpan(customPayload, 2), 0x8000);
        Assert.Throws<InvalidDataException>(() => SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>> { ["missile.simdef"] = badFlags }));
        byte[] badFpa = (byte[])customPack.Clone();
        BinaryPrimitives.WriteDoubleLittleEndian(badFpa.AsSpan(customPayload + 4, 8), 25.0);
        Assert.Throws<InvalidDataException>(() => SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>> { ["missile.simdef"] = badFpa }));
        byte[] badNaN = (byte[])customPack.Clone();
        BinaryPrimitives.WriteDoubleLittleEndian(badNaN.AsSpan(customPayload + 12, 8), double.NaN);
        Assert.Throws<InvalidDataException>(() => SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>> { ["missile.simdef"] = badNaN }));
        byte[] truncated = customPack.AsSpan(0, customPack.Length - 8).ToArray();
        Assert.ThrowsAny<Exception>(() => SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>> { ["missile.simdef"] = truncated }));
    }

    [Fact]
    public void Gen4WarmedMultiBodyTicksWithActiveDircmAndFlaresAreZeroAllocationAndTwinExact()
    {
        const double Dt120 = 1.0 / 120.0;
        string targetAirframe = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "synthetic-airframe.yaml")) + "\n" + """
            thermal_source:
              profile: default_aircraft
              afterburner_on: true
            """;
        const string podYaml = """
            role: ordnance
            launch_mass_kg: 10.0
            inertia_kgm2: [0.05, 1.0]
            reference:
              area_m2: 0.01
              length_m: 0.5
            aero:
              cx_k_lin: 1.0
              dist_from_cm_to_stab_m: 0.1
              wdk_lin: [0.05, 0.1, 0.1]
              drag_curve:
                - [0.0, 0.3]
                - [1.0, 0.4]
                - [3.0, 0.5]
            sensor_mounts:
              - kind: dircm
                asset: dircm.simdef
                offset_body_m: [0.0, 0.0, 0.0]
                mount_to_body: [0.0, 0.0, 0.0, 1.0]
            """;
        string tempDir = Path.Combine(Path.GetTempPath(), $"skydwell-gen4-alloc-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            File.WriteAllBytes(Path.Combine(tempDir, "air.simdef"), ConfigBaker.Bake(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "air.yaml"))));
            File.WriteAllBytes(Path.Combine(tempDir, "airframe.simdef"), ConfigBaker.Bake(targetAirframe));
            File.WriteAllBytes(Path.Combine(tempDir, "pod.simdef"), ConfigBaker.Bake(podYaml));
            File.WriteAllBytes(Path.Combine(tempDir, "missile.simdef"), ConfigBaker.Bake(BuildGen4MissileYaml(includeMotor: false)));
            File.WriteAllBytes(Path.Combine(tempDir, "dircm.simdef"), ConfigBaker.Bake(
                "role: dircm\nkind: laser\nemission_bands: [mwir_cont]\npower_w: 0.05\ndivergence_rad: 0.01\njitter_sigma_rad: 0.0\nmax_slew_rate_radps: 10.0"));
            File.WriteAllBytes(Path.Combine(tempDir, "flare.simdef"), ConfigBaker.Bake("""
                role: ballistic
                kind: flare
                mass_kg: 0.25
                caliber_m: 0.05
                dispersion_rad: 0.01
                cd_curve:
                  - [0.0, 0.6]
                  - [1.0, 0.7]
                  - [3.0, 0.9]
                decoy:
                  bloom_time_s: 0.2
                  bloom_area_multiplier: 4.0
                  burn_time_s: 60.0
                  peak_intensity: 1.0
                flare_thermal:
                  rise_time_s: 0.08
                  burn_time_s: 60.0
                  min_mass_fraction: 0.35
                  thruster_force_n: 80.0
                  thruster_burn_s: 0.8
                  uvc_peak_wsr: 0
                  near_uv_peak_wsr: 0
                  swir_peak_wsr: 65.0
                  mwir_cont_peak_wsr: 80.0
                  mwir_plume_peak_wsr: 600.0
                  lwir_peak_wsr: 80.0
                """));
            SimDefSet assets = SimDef.LoadDirectory(tempDir, ["air.simdef", "airframe.simdef", "pod.simdef", "missile.simdef", "dircm.simdef", "flare.simdef"]);

            SimWorld Create(out EntityHandle targetOut, out EntityHandle platformOut, out EntityHandle missileOut)
            {
                SimWorld w = SimWorld.CreateMultiBody(Dt120, 73UL, 12, 128, assets.ConfigSetHash);
                var targetState = new FlightState(new Vec3d(4000.0, 0.0, 5000.0), new Vec3d(200.0, 0.0, 0.0), new Quatd(0.0, 0.0, 0.0, 1.0), default);
                targetOut = w.SpawnAirframe(assets, "airframe.simdef", "air.simdef", null, in targetState);
                w.SetAirframeInput(targetOut, new PlayerInput { ThrottleLin = 0.9 });
                var platformState = new OrdnanceState(new Vec3d(2000.0, 0.0, 5000.0), new Vec3d(0.0, 0.0, 0.0), new Quatd(0.0, 0.0, 0.0, 1.0), default, 0.0);
                platformOut = w.SpawnOrdnance(assets, "pod.simdef", "air.simdef", in platformState);
                var cue = new DircmCue
                {
                    Valid = true,
                    DirectionWorld = new Vec3d(-1.0, 0.0, 0.0),
                    RangeM = 2000.0,
                    VictimPassband = SpectralBandMask.MwirCont,
                    DomeCosineAlpha = 1.0,
                    CueToken = 3,
                };
                w.SetDircmCue(platformOut, in cue);
                var missileState = new OrdnanceState(new Vec3d(0.0, 0.0, 5000.0), new Vec3d(300.0, 0.0, 0.0), new Quatd(0.0, 0.0, 0.0, 1.0), default, 0.0);
                missileOut = w.SpawnOrdnance(assets, "missile.simdef", "air.simdef", in missileState);
                return w;
            }

            static List<EntityHandle> ReleaseFlares(SimWorld w, SimDefSet assets, EntityHandle target)
            {
                var released = new List<EntityHandle>();
                int spawned = w.DispenseFlare(assets, "flare.simdef", "air.simdef", target, out _, flareCount: 4, releaseSpanS: 0.08, ejectionVelocityBodyMps: new Vec3d(0.0, 35.0, 0.0));
                Assert.Equal(4, spawned);
                var events = new CausalEvent[64];
                int count = w.Events.Drain(events);
                for (int e = 0; e < count; e++)
                {
                    if (events[e].Code == EventCode.FlareDeployed && events[e].Subject == target)
                    {
                        released.Add(events[e].Target);
                    }
                }

                return released;
            }

            SimWorld world = Create(out EntityHandle target, out EntityHandle platform, out EntityHandle missile);
            SimWorld twin = Create(out EntityHandle twinTarget, out _, out _);
            SimWorld.AdvanceSteps(ref world, default, 12, Dt120);
            SimWorld.AdvanceSteps(ref twin, default, 12, Dt120);

            // A third throwaway world warms tiered JIT/runtime paths; measured worlds stay at tick 12.
            SimWorld jitWarm = Create(out EntityHandle jitTarget, out _, out _);
            SimWorld.AdvanceSteps(ref jitWarm, default, 700, Dt120);

            List<EntityHandle> flares = ReleaseFlares(world, assets, target);
            List<EntityHandle> twinFlares = ReleaseFlares(twin, assets, twinTarget);
            List<EntityHandle> jitFlares = ReleaseFlares(jitWarm, assets, jitTarget);
            Assert.Equal(4, flares.Count);
            Assert.Equal(4, twinFlares.Count);
            Assert.Equal(4, jitFlares.Count);

            byte[] warmWorld = new byte[32];
            byte[] warmTwin = new byte[32];
            SimWorld.ComputeStateHash(in world, warmWorld);
            SimWorld.ComputeStateHash(in twin, warmTwin);
            Assert.Equal(warmWorld, warmTwin);

            int gen0Before = GC.CollectionCount(0);
            long allocBefore = GC.GetAllocatedBytesForCurrentThread();
            SimWorld.AdvanceSteps(ref world, default, 1000, Dt120);
            long allocAfter = GC.GetAllocatedBytesForCurrentThread();
            int gen0After = GC.CollectionCount(0);
            SimWorld.AdvanceSteps(ref twin, default, 1000, Dt120);
            Assert.Equal(0L, allocAfter - allocBefore);
            Assert.Equal(gen0Before, gen0After);

            byte[] hashWorld = new byte[32];
            byte[] hashTwin = new byte[32];
            SimWorld.ComputeStateHash(in world, hashWorld);
            SimWorld.ComputeStateHash(in twin, hashTwin);
            Assert.Equal(hashWorld, hashTwin);
            Assert.NotEqual(warmWorld, hashWorld);
            Assert.Equal(0UL, world.Events.DroppedEventCount);
            Assert.True(world.TryGetIrSeekerState(missile, out IrSeekerState seeker, out _));
            Assert.True(seeker.Iir.Initialized && seeker.Iir.FrameCount >= 250ul, $"Gen4 FPA must have rendered during measured ticks, frames={seeker.Iir.FrameCount}.");
            Assert.True(seeker.TickCount >= 1012ul, $"Seeker tick count should advance across measured ticks, ticks={seeker.TickCount} simTime={seeker.SimTimeS:F3} frames={seeker.Iir.FrameCount} phase={seeker.Phase}.");
            Assert.Equal(IrSeekerPhase.Locked, seeker.Phase);
            Assert.True(world.TryGetDircmBeam(platform, out DircmBeam beam));
            Assert.True(world.TryGetDircmState(platform, out DircmState dircmState));
            Assert.True(beam.Valid && beam.Emitting && dircmState.Engaged, $"DIRCM must be physically active during the allocation window, valid={beam.Valid} emitting={beam.Emitting} engaged={dircmState.Engaged}.");
            Assert.True(beam.PowerW > 0.0);
            Assert.True(beam.OnDomeIrradianceWm2[(int)SpectralBand.MwirCont] > 0.0, "Cued DIRCM diagnostic should record positive on-dome energy for the active beam.");
            int activeFlares = 0;
            foreach (EntityHandle flare in flares)
            {
                Assert.True(world.TryGetBallisticState(flare, out BallisticState flareState));
                Assert.True(flareState.Active && flareState.FlightTimeS > 8.0, "Long-burn flare must remain active through the 1000-tick window.");
                activeFlares++;
            }

            Assert.Equal(4, activeFlares);
            Assert.True(world.Entities.IsAlive(target) && world.Entities.IsAlive(missile), "Target and missile should remain alive through the measured window.");
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void Gen4WorldCloneSnapshotAndComputeStateHashParityMidEngagementWithFlares()
    {
        SimDefSet assets = LoadClosedLoopAssets();
        SimWorld source = CreateClosedLoopWorld(assets, afterburning: true, ClosedLoopLaunchRangeM, out EntityHandle target, out EntityHandle missile);
        var flares = new List<EntityHandle>();
        int releaseStep = -1;
        for (int step = 0; step < 400; step++)
        {
            if (releaseStep < 0 && source.Entities.IsAlive(target) && source.Entities.IsAlive(missile) &&
                source.TryGetAirframeState(target, out FlightState targetBefore, out _) &&
                source.TryGetOrdnanceState(missile, out OrdnanceState missileBefore, out _) &&
                DistanceM(missileBefore.PositionM, targetBefore.PositionM) <= 700.0)
            {
                int spawned = source.DispenseFlare(assets, SpectralFlareKey, "air.simdef", target, out _, flareCount: 4, releaseSpanS: 0.06, ejectionVelocityBodyMps: new Vec3d(0.0, 35.0, 0.0));
                Assert.Equal(4, spawned);
                releaseStep = step;
                var releaseEvents = new CausalEvent[64];
                int eventCount = source.Events.Drain(releaseEvents);
                for (int e = 0; e < eventCount; e++)
                {
                    if (releaseEvents[e].Code == EventCode.FlareDeployed && releaseEvents[e].Subject == target)
                    {
                        flares.Add(releaseEvents[e].Target);
                    }
                }

                Assert.Equal(4, flares.Count);
            }

            SimWorld.AdvanceSteps(ref source, default, 1, Dt);
            if (releaseStep >= 0 && step >= releaseStep + 8)
            {
                break;
            }
        }

        Assert.True(releaseStep >= 0);
        Assert.True(source.TryGetIrSeekerState(missile, out IrSeekerState snapSeeker, out IrSeekerDiagnostics snapDiag));
        Assert.True(snapSeeker.Iir.Initialized && snapSeeker.Iir.FrameCount > 0ul);
        Assert.True(snapDiag.Tone, $"Snapshot must capture active Gen4 tone; phase={snapSeeker.Phase} tone={snapDiag.Tone} frame={snapDiag.FrameUpdated}.");
        Assert.True(snapSeeker.Phase is IrSeekerPhase.Locked or IrSeekerPhase.Coasting);
        Assert.True(snapSeeker.TickCount > 0ul && snapSeeker.SimTimeS > 0.0);
        var snapFlareStates = new Dictionary<EntityHandle, BallisticState>();
        int activeAtSnap = 0;
        foreach (EntityHandle flare in flares)
        {
            Assert.True(source.TryGetBallisticState(flare, out BallisticState fs));
            snapFlareStates[flare] = fs;
            if (fs.Active && fs.FlightTimeS > 0.0)
            {
                activeAtSnap++;
            }
        }

        Assert.Equal(4, activeAtSnap);
        byte[] hashBefore = WorldHash(source);
        SimWorld clone = SimWorld.CreateMultiBody(Dt, 0UL, 24, 256, assets.ConfigSetHash);
        SimWorld.CloneForScratch(in source, ref clone);
        SimSnapshot snapshot = SimWorld.CaptureSnapshot(in source);
        SimWorld restored = SimWorld.CreateMultiBody(Dt, 0UL, 24, 256, assets.ConfigSetHash);
        Assert.True(SimWorld.TryRestoreSnapshot(in snapshot, ref restored));
        Assert.Equal(hashBefore, WorldHash(clone));
        Assert.Equal(hashBefore, WorldHash(restored));
        AssertGen4ActiveParity(source, clone, missile, target, flares, "clone immediately after CopyTo");
        AssertGen4ActiveParity(source, restored, missile, target, flares, "snapshot restore before stepping");

        const int paritySteps = 60;
        SimWorld.AdvanceSteps(ref source, default, paritySteps, Dt);
        SimWorld.AdvanceSteps(ref clone, default, paritySteps, Dt);
        SimWorld.AdvanceSteps(ref restored, default, paritySteps, Dt);
        byte[] hashSource = WorldHash(source);
        Assert.NotEqual(hashBefore, hashSource);
        Assert.Equal(hashSource, WorldHash(clone));
        Assert.Equal(hashSource, WorldHash(restored));
        AssertGen4ActiveParity(source, clone, missile, target, flares, "clone after 60 lockstep ticks");
        AssertGen4ActiveParity(source, restored, missile, target, flares, "snapshot restore after 60 lockstep ticks");
        Assert.True(source.TryGetIrSeekerState(missile, out IrSeekerState finalSeeker, out _));
        Assert.True(finalSeeker.TickCount > snapSeeker.TickCount);
        Assert.True(finalSeeker.Iir.FrameCount > snapSeeker.Iir.FrameCount);
        Assert.True(finalSeeker.Iir.TemplateValid || finalSeeker.Iir.Tracks[0].Valid || finalSeeker.Iir.Phase == IrSeekerPhase.Lost);
        foreach (EntityHandle flare in flares)
        {
            Assert.True(source.TryGetBallisticState(flare, out BallisticState finalFlare));
            Assert.True(finalFlare.FlightTimeS > snapFlareStates[flare].FlightTimeS + 0.4);
            Assert.True(finalFlare.Active && finalFlare.Intensity > 0.0);
        }
    }

    // =====================================================================================
    // Closed-loop SimWorld helpers (blind Gen4 assets; same fixture geometry as Phase 4B)
    // =====================================================================================

    private sealed class ClosedLoopFlight
    {
        public bool TargetDestroyed;
        public bool MissileAliveAtEnd;
        public bool TargetAliveAtEnd;
        public bool SawFuzeTriggered;
        public bool SawEntityDestroyedTarget;
        public bool SawDirectImpact;
        public bool SawSweptCpaReason;
        public int Steps;
        public int FlaresDispensed;
        public int FlareReleaseStep = -1;
        public int FirstLockStep = -1;
        public int FirstLostStep = -1;
        public bool EverTone;
        public bool EverLocked;
        public bool EverLost;
        public bool EverCoasting;
        public bool EverNccCoast;
        public bool EverSaturationCoast;
        public bool EverGimbalSlaving;
        public bool EverResolved;
        public int MaxCoastTriggerCount;
        public int MaxFrameCount;
        public int MaxBreakLockCount;
        public double MinDistanceM = double.PositiveInfinity;
        public double MinSweptCpaM = double.PositiveInfinity;
        public double MaxTrackVsTargetDeg;
        public double MaxAbsCmdRateRadps;
        public double MaxAbsMissileVelocityY;
        public bool EverOpticalTgo;
        public bool EverOpticalClosure;
        public IrSeekerPhase FinalPhase;
        public bool FinalTone;
        public string LastFailure = string.Empty;
    }

    private static string MotorYaml() => """
        motor:
          stages:
            - delay_s: 0.0
              burn_time_s: 4.0
              propellant_mass_kg: 27.0
              sea_level_thrust_n: 12000.0
              vacuum_thrust_n: 13500.0
        """;

    private static string BuildTargetThermalAirframeYaml(bool afterburner)
    {
        string synthetic = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "synthetic-airframe.yaml"));
        return synthetic + "\n" + $"""
            thermal_source:
              profile: default_aircraft
              afterburner_on: {(afterburner ? "true" : "false")}
            """;
    }

    private static string BuildThermalFlareYaml(double swirPeakWsr, double mwirContPeakWsr, double mwirPlumePeakWsr, double lwirPeakWsr)
    {
        var inv = CultureInfo.InvariantCulture;
        return $"""
            role: ballistic
            kind: flare
            mass_kg: 0.25
            caliber_m: 0.05
            dispersion_rad: 0.01
            cd_curve:
              - [0.0, 0.6]
              - [1.0, 0.7]
              - [3.0, 0.9]
            decoy:
              bloom_time_s: 0.2
              bloom_area_multiplier: 4.0
              burn_time_s: 4.5
              peak_intensity: 1.0
            flare_thermal:
              rise_time_s: 0.08
              burn_time_s: 4.5
              min_mass_fraction: 0.35
              thruster_force_n: 80.0
              thruster_burn_s: 0.8
              uvc_peak_wsr: 0
              near_uv_peak_wsr: 0
              swir_peak_wsr: {swirPeakWsr.ToString("R", inv)}
              mwir_cont_peak_wsr: {mwirContPeakWsr.ToString("R", inv)}
              mwir_plume_peak_wsr: {mwirPlumePeakWsr.ToString("R", inv)}
              lwir_peak_wsr: {lwirPeakWsr.ToString("R", inv)}
            """;
    }

    [Fact]
    public void Gen4GimbalSlewNeverExceedsPerTickRateBudgetAndInvariantRejectsMirrorDrift()
    {
        IrSeekerSpec spec = IrSeekerSpec.Default(IrSeekerKind.Gen4Iir) with
        {
            MaxSlewRateRadps = 0.05,
            GimbalLimitRad = 0.6,
        };
        OpticalEnvironment env = NightEnvironment();
        Vec3d sensor = new(0.0, 0.0, 5000.0);
        Quatd identity = new(0.0, 0.0, 0.0, 1.0);
        const double dt = 1.0 / 120.0;
        double range = 1500.0;
        Vec3d targetPos = new(range, range * Math.Tan(0.025), 5000.0);
        RadiantPrimitive[] scene = { MakePrimitive(targetPos, 20.0, 1000.0) };
        var beams = Array.Empty<DircmBeam>();
        IrSeekerState state = default;
        Vec3d previousGimbal = new(1.0, 0.0, 0.0);
        double maxStep = spec.MaxSlewRateRadps * dt;
        bool sawLocked = false;
        for (int t = 0; t < 30; t++)
        {
            _ = EvalTick(spec, ref state, scene, beams, env, sensor, default, identity, t * dt, dt, out _, out _);
            if (state.Phase == IrSeekerPhase.Locked)
            {
                sawLocked = true;
            }

            double step = AngleRad(previousGimbal, state.GimbalDirBody);
            Assert.True(step <= maxStep + 1e-9, $"Tick {t} gimbal moved {step:E3} rad, exceeding the single-tick budget {maxStep:E3} rad.");
            previousGimbal = state.GimbalDirBody;
        }

        Assert.True(sawLocked, "Off-axis target should acquire within 30 slow-slew ticks.");
        Assert.Equal(IrSeekerPhase.Locked, state.Phase);
        Gen4IirKernel.ValidateState(in state, in spec);
        IrSeekerState driftedLos = state with { Iir = state.Iir with { LosDirWorld = new Vec3d(1.0, 0.0, 0.0) } };
        Assert.Throws<InvalidOperationException>(() => Gen4IirKernel.ValidateState(in driftedLos, in spec));
        IrSeekerState driftedCoast = state with { Iir = state.Iir with { CoastElapsedS = state.Iir.CoastElapsedS + 0.01 } };
        Assert.Throws<InvalidOperationException>(() => Gen4IirKernel.ValidateState(in driftedCoast, in spec));
    }

    [Fact]
    public void Gen4MultiBlobPersistencePreservesTargetSlotWhenOverEightPointBlobsCompete()
    {
        IrSeekerSpec spec = IrSeekerSpec.Default(IrSeekerKind.Gen4Iir) with
        {
            IirCapabilityFlags = IirCapabilityFlags.MultiBlobPersistence,
        };
        OpticalEnvironment env = NightEnvironment();
        Vec3d sensor = new(0.0, 0.0, 5000.0);
        Quatd identity = new(0.0, 0.0, 0.0, 1.0);
        const double dt = 1.0 / 30.0;
        const double range = 1500.0;
        double pixelScale = range * spec.IfovRad;
        // All nine flares sit on rows below the target so the target is the first point blob
        // in scan order and therefore holds a slot even before eviction pressure begins.
        (double U, double V)[] flareOffsets =
        {
            (-12.0, 8.0), (-4.0, 8.0), (4.0, 8.0), (12.0, 8.0), (-8.0, 12.0),
            (0.0, 12.0), (8.0, 12.0), (-4.0, 16.0), (4.0, 16.0),
        };
        var primitives = new List<RadiantPrimitive> { MakePrimitive(new Vec3d(range, 0.0, 5000.0), 1.0, 27.0, opaque: true) };
        foreach ((double u, double v) in flareOffsets)
        {
            primitives.Add(MakePrimitive(
                new Vec3d(range, u * pixelScale, 5000.0 + (v * pixelScale)),
                1.0,
                22.0,
                opaque: false));
        }

        RadiantPrimitive[] scene = primitives.ToArray();
        var beams = Array.Empty<DircmBeam>();
        IrSeekerState state = default;
        int targetIndex = -1;
        uint previousAge = 0;
        int lockedTicks = 0;
        bool sawCrowdedFrame = false;
        int maxCcl = 0;
        for (int t = 0; t < 16; t++)
        {
            _ = EvalTick(spec, ref state, scene, beams, env, sensor, default, identity, t * dt, dt, out _, out IrSeekerDiagnostics diag);
            if (state.Phase != IrSeekerPhase.Locked)
            {
                continue;
            }

            int index = state.Iir.TargetTrackIndex;
            Assert.True(index >= 0 && index < IirBlobTrackSlots.Length, $"Locked tick {t} must own a persistent target slot, index={index}; diameter={state.Iir.LastDiameterPx:F2} resolved={diag.ResolvedRegime} ccl={diag.CclBlobCount} centroid=({diag.TargetCentroidU:F1},{diag.TargetCentroidV:F1}).");
            if (targetIndex < 0)
            {
                targetIndex = index;
            }
            else
            {
                Assert.Equal(targetIndex, index);
                Assert.True(state.Iir.Tracks[index].AgeFrames > previousAge, $"Target slot {index} must be the same matched track across frames.");
            }

            Assert.True(state.Iir.Tracks[index].Valid && state.Iir.Tracks[index].MissedFrames == 0);
            Assert.InRange(diag.TargetCentroidU, 29.5, 33.5);
            Assert.InRange(diag.TargetCentroidV, 29.5, 33.5);
            previousAge = state.Iir.Tracks[index].AgeFrames;
            lockedTicks++;
            maxCcl = Math.Max(maxCcl, diag.CclBlobCount);
            if (diag.CclBlobCount >= 9)
            {
                sawCrowdedFrame = true;
            }
        }

        Assert.True(lockedTicks >= 8, $"Expected at least 8 locked point-tracking frames, got {lockedTicks}.");
        Assert.True(sawCrowdedFrame, $"Scenario should exceed the eight-slot point-track capacity with separate CCL blobs; maxCcl={maxCcl} lockedTicks={lockedTicks}.");
        Assert.Equal(targetIndex, state.Iir.TargetTrackIndex);
    }

    [Fact]
    public void Gen4GimbalLimitClampsOffAxisAcquisitionAndPassesStateValidation()
    {
        // An off-axis target just outside the 0.01 rad mechanical limit but inside the 3.5 deg
        // FOV is acquired while the gimbal slews at 3 rad/s. The accepted-lock recenter must
        // clamp the returned gimbal vector, not discard the clamp by value.
        IrSeekerSpec spec = IrSeekerSpec.Default(IrSeekerKind.Gen4Iir) with
        {
            MaxSlewRateRadps = 3.0,
            GimbalLimitRad = 0.01,
        };
        OpticalEnvironment env = NightEnvironment();
        Vec3d sensor = new(0.0, 0.0, 5000.0);
        Quatd identity = new(0.0, 0.0, 0.0, 1.0);
        const double dt = 1.0 / 30.0;
        const double range = 1500.0;
        const double offAxisRad = 0.015;
        var primitives = new[] { MakePrimitive(new Vec3d(range, range * Math.Tan(offAxisRad), 5000.0), 20.0, 1000.0) };
        var beams = Array.Empty<DircmBeam>();
        IrSeekerState state = default;
        bool sawLimit = false;
        bool sawLockedBeforeClamp = false;
        for (int t = 0; t < 12; t++)
        {
            bool tone = EvalTick(spec, ref state, primitives, beams, env, sensor, default, identity, t * dt, dt, out _, out IrSeekerDiagnostics diag);
            Gen4IirKernel.ValidateState(in state, in spec);
            double gimbalAngle = AngleRad(new Vec3d(1.0, 0.0, 0.0), state.GimbalDirBody);
            Assert.True(gimbalAngle <= spec.GimbalLimitRad + 1e-9, $"Tick {t}: gimbal angle {gimbalAngle:E6} rad exceeds mechanical limit {spec.GimbalLimitRad:E6} rad.");
            if (t <= 1)
            {
                Assert.Equal(IrSeekerPhase.Searching, state.Phase);
            }

            if (t >= 2)
            {
                Assert.True(state.Phase == IrSeekerPhase.Locked && tone, $"Tick {t}: off-axis target should stay locked; phase={state.Phase} tone={tone}.");
                sawLockedBeforeClamp = true;
                sawLimit |= state.Iir.GimbalAtLimit || diag.GimbalAtLimit;
                double losAngle = AngleRad(new Vec3d(1.0, 0.0, 0.0), state.Iir.LosDirWorld);
                Assert.True(losAngle > spec.GimbalLimitRad + 0.003, $"Tick {t}: target LOS {losAngle:E4} rad must lie beyond the clamp limit {spec.GimbalLimitRad:E4} rad.");
            }
        }

        Assert.True(sawLockedBeforeClamp, "Off-axis target inside the FOV should acquire despite lying beyond the mechanical stop.");
        Assert.True(sawLimit, "Clamped recenter must report GimbalAtLimit in state/diagnostics.");
        Assert.Equal(0u, state.Iir.BreakLockCount);
        Assert.Equal(0u, state.Iir.CoastTriggerCount);
    }

    [Fact]
    public void Gen4ResolvedAdditiveRadianceIsContinuousAtRpxThresholdAndMatchesSurfaceBrightness()
    {
        OpticalEnvironment env = NightEnvironment();
        Vec3d sensor = new(0.0, 0.0, 5000.0);
        Quatd identity = new(0.0, 0.0, 0.0, 1.0);
        IrSeekerSpec spec = IrSeekerSpec.Default(IrSeekerKind.Gen4Iir) with { IirCapabilityFlags = IirCapabilityFlags.None };
        var rasterizer = new CpuIirRasterizer();
        var frame = new float[4096];

        float[] Render(params RadiantPrimitive[] primitives)
        {
            Gen4IirState prior = default;
            rasterizer.Rasterize(in spec, in prior, primitives, ReadOnlySpan<DircmBeam>.Empty, in env, sensor, default, identity, 0.5, 1.0 / 30.0, true, true, frame, out _, out _);
            return (float[])frame.Clone();
        }

        static double AreaForRpx(double rPx, double rangeM, double ifovRad)
        {
            double effRadiusM = rangeM * Math.Tan(rPx * ifovRad);
            return Math.PI * effRadiusM * effRadiusM;
        }

        static double PathTau(IrSeekerSpec seekerSpec, OpticalEnvironment opticalEnv, Vec3d fromM, RadiantPrimitive primitive)
        {
            var request = new OpticalPathRequest
            {
                FromM = fromM,
                ToM = primitive.PositionM,
                Bands = SpectralBandMask.MwirCont,
                Target = primitive,
                IfovRad = seekerSpec.IfovRad,
            };
            OpticalPathResult result = OpticalPathIntegrator.Evaluate(in opticalEnv, in request);
            Assert.False(result.Occluded);
            return result.GetTransmittanceLin(SpectralBand.MwirCont);
        }

        double omega = spec.IfovRad * spec.IfovRad;
        const double boundaryRangeM = 1000.0;
        const double boundaryIntensityWsr = 1000.0;
        RadiantPrimitive below = MakePrimitive(new Vec3d(boundaryRangeM, 0.0, 5000.0), AreaForRpx(0.74, boundaryRangeM, spec.IfovRad), boundaryIntensityWsr, opaque: false);
        RadiantPrimitive above = MakePrimitive(new Vec3d(boundaryRangeM, 0.0, 5000.0), AreaForRpx(0.76, boundaryRangeM, spec.IfovRad), boundaryIntensityWsr, opaque: false);
        float[] background = Render();
        float[] withBelow = Render(below);
        float[] withAbove = Render(above);
        int center = (32 * 64) + 32;
        double deltaBelow = withBelow[center] - background[center];
        double deltaAbove = withAbove[center] - background[center];
        double tau = PathTau(spec, env, sensor, above);
        double eTgt = tau * boundaryIntensityWsr / (boundaryRangeM * boundaryRangeM);
        double expectedBelow = 0.140625 * eTgt; // 2x2 splat at .25 eTgt per pixel, PSF sums .5625 into the centre pixel.
        double expectedAbove = 0.5625 * (tau * boundaryIntensityWsr * omega / above.ProjectedAreaM2);
        Assert.InRange(deltaBelow / expectedBelow, 0.94, 1.06);
        Assert.InRange(deltaAbove / expectedAbove, 0.94, 1.06);
        double expectedRatio = expectedAbove / expectedBelow;
        double actualRatio = deltaAbove / deltaBelow;
        Assert.InRange(actualRatio, expectedRatio * 0.94, expectedRatio * 1.06);
        Assert.True(actualRatio > 1.5 && actualRatio < 3.0, $"Resolved/unresolved centre radiance should bridge within one quantization step, got ratio {actualRatio:F3} (old double-invR2 ratio was ~1e-6).");
        Assert.True(deltaAbove > 1.0e-4, $"Resolved additive bloom must be macro-visible, got {deltaAbove:E3} W/m^2.");

        // A resolved rocket/afterburner plume at 1.4 km keeps surface-brightness normalization:
        // frame-integrated energy = covered pixel count * (tau * I / area) * omega.
        const double plumeRangeM = 1400.0;
        const double plumeAreaM2 = 20.0;
        const double plumeIntensityWsr = 1000.0;
        RadiantPrimitive plume = MakePrimitive(new Vec3d(plumeRangeM, 0.0, 5000.0), plumeAreaM2, plumeIntensityWsr, opaque: false);
        double plumeRpx = Math.Atan(Math.Sqrt(plumeAreaM2 / Math.PI) / plumeRangeM) / spec.IfovRad;
        Assert.True(plumeRpx >= 0.75, $"Plume fixture must be resolved, r_px={plumeRpx:F3}.");
        float[] withPlume = Render(plume);
        double plumeDeltaSum = 0.0;
        for (int i = 0; i < 4096; i++)
        {
            plumeDeltaSum += withPlume[i] - background[i];
        }

        int covered = 0;
        for (int py = 0; py < 64; py++)
        {
            for (int px = 0; px < 64; px++)
            {
                double dx = px - 31.5;
                double dy = py - 31.5;
                double dSq = (dx * dx) + (dy * dy);
                if (dSq < plumeRpx * plumeRpx || (dSq == plumeRpx * plumeRpx && (dx < 0.0 || (dx == 0.0 && dy < 0.0))))
                {
                    covered++;
                }
            }
        }

        double plumeTau = PathTau(spec, env, sensor, plume);
        double plumePixel = plumeTau * plumeIntensityWsr * omega / plumeAreaM2;
        Assert.True(covered > 0);
        Assert.InRange(plumeDeltaSum / (plumePixel * covered), 0.92, 1.08);
    }

    [Fact]
    public void Gen4SubPixelOpaqueNozzleDoesNotWriteZBufferOrPunchHoleInResolvedSkin()
    {
        OpticalEnvironment env = NightEnvironment();
        Vec3d sensor = new(0.0, 0.0, 5000.0);
        Quatd identity = new(0.0, 0.0, 0.0, 1.0);
        IrSeekerSpec spec = IrSeekerSpec.Default(IrSeekerKind.Gen4Iir) with { IirCapabilityFlags = IirCapabilityFlags.None };
        var rasterizer = new CpuIirRasterizer();
        var frame = new float[4096];

        float[] Render(params RadiantPrimitive[] primitives)
        {
            Gen4IirState prior = default;
            rasterizer.Rasterize(in spec, in prior, primitives, ReadOnlySpan<DircmBeam>.Empty, in env, sensor, default, identity, 0.5, 1.0 / 30.0, true, true, frame, out _, out _);
            return (float[])frame.Clone();
        }

        static double AreaForRpx(double rPx, double rangeM, double ifovRad)
        {
            double effRadiusM = rangeM * Math.Tan(rPx * ifovRad);
            return Math.PI * effRadiusM * effRadiusM;
        }

        static double PathTau(IrSeekerSpec seekerSpec, OpticalEnvironment opticalEnv, Vec3d fromM, RadiantPrimitive primitive)
        {
            var request = new OpticalPathRequest
            {
                FromM = fromM,
                ToM = primitive.PositionM,
                Bands = SpectralBandMask.MwirCont,
                Target = primitive,
                IfovRad = seekerSpec.IfovRad,
            };
            OpticalPathResult result = OpticalPathIntegrator.Evaluate(in opticalEnv, in request);
            Assert.False(result.Occluded);
            return result.GetTransmittanceLin(SpectralBand.MwirCont);
        }

        // Tiny near nozzle/intake in front of the fuselage: r_px = 0.04, far inside the unresolved
        // 2x2 splat regime. It is drawn first because opaque solids sort front-to-back by range.
        const double nozzleRangeM = 1000.0;
        const double nozzleIntensityWsr = 100.0;
        RadiantPrimitive nozzle = MakePrimitive(new Vec3d(nozzleRangeM, 0.0, 5000.0), AreaForRpx(0.04, nozzleRangeM, spec.IfovRad), nozzleIntensityWsr, opaque: true);
        int[] centrePixels = { (31 * 64) + 31, (32 * 64) + 31, (31 * 64) + 32, (32 * 64) + 32 };
        float[] background = Render();
        float[] nozzleOnly = Render(nozzle);
        Assert.True(nozzleOnly[centrePixels[3]] - background[centrePixels[3]] > 1.0e-6, "Sub-pixel nozzle must still contribute its energy-conserving splat.");

        // Mid-range resolved skin at 1.5 km (r_px ~ 1.37): the nearer sub-pixel nozzle must not
        // leave its 2x2 depth footprint carved out of the later, larger fuselage disk.
        const double skinRangeM = 1500.0;
        RadiantPrimitive skin = MakePrimitive(new Vec3d(skinRangeM, 0.0, 5000.0), 12.0, 1000.0, opaque: true);
        float[] skinOnly = Render(skin);
        float[] nozzleThenSkin = Render(nozzle, skin);
        foreach (int pixel in centrePixels)
        {
            Assert.True(skinOnly[pixel] > 1.0e-5, $"Resolved skin centre must be visible, got {skinOnly[pixel]:E3}.");
            Assert.InRange(nozzleThenSkin[pixel] - skinOnly[pixel], -1.0e-6, 1.0e-6);
            Assert.True(nozzleThenSkin[pixel] > 1.0e-5, $"Sub-pixel nozzle punched an occlusion hole at pixel {pixel}: value {nozzleThenSkin[pixel]:E3}.");
        }

        // Long range: both the nozzle and the now sub-pixel fuselage are unresolved opaque splats.
        // Neither writes depth, so the farther fuselage energy is still accumulated rather than
        // rejected by the near nozzle's stale zBuf value.
        const double farRangeM = 8000.0;
        const double farIntensityWsr = 50000.0;
        RadiantPrimitive farFuselage = MakePrimitive(new Vec3d(farRangeM, 0.0, 5000.0), 12.0, farIntensityWsr, opaque: true);
        float[] nozzleThenFar = Render(nozzle, farFuselage);
        double deltaSum = 0.0;
        for (int i = 0; i < 4096; i++)
        {
            deltaSum += nozzleThenFar[i] - background[i];
        }

        double nearEnergy = PathTau(spec, env, sensor, nozzle) * nozzleIntensityWsr / (nozzleRangeM * nozzleRangeM);
        double farEnergy = PathTau(spec, env, sensor, farFuselage) * farIntensityWsr / (farRangeM * farRangeM);
        Assert.InRange(deltaSum / (nearEnergy + farEnergy), 0.9, 1.1);
        Assert.True(deltaSum > nearEnergy * 2.0, $"Far unresolved fuselage energy was dropped by the nearer nozzle: delta={deltaSum:E3} nearOnly={nearEnergy:E3} far={farEnergy:E3}.");
    }

    [Fact]
    public void Gen4CustomScanFovRoundTripsSections24And26AndRejectsTamperedIfov()
    {
        foreach (string fovKey in new[] { "scan_fov_rad", "field_of_view_rad" })
        {
            string yaml = BuildGen4MissileYaml(extraSeekerYaml: $"\n  {fovKey}: 0.04");
            byte[] pack = ConfigBaker.Bake(yaml);
            int section24 = FindSectionPayloadOffset(pack, 24);
            int section26 = FindSectionPayloadOffset(pack, 26);
            int section27 = FindSectionPayloadOffset(pack, 27);
            Assert.True(section24 > 0 && section26 > section24 && section27 > section26, $"{fovKey}: expected sections 24, 26 and 27 in order.");
            Assert.Equal(268u, BinaryPrimitives.ReadUInt32LittleEndian(pack.AsSpan(section24 - 4, 4)));
            Assert.Equal(0.04, BinaryPrimitives.ReadDoubleLittleEndian(pack.AsSpan(section24 + 4 + (7 * sizeof(double)), sizeof(double))));
            Assert.Equal(8u, BinaryPrimitives.ReadUInt32LittleEndian(pack.AsSpan(section26 - 4, 4)));
            Assert.Equal(0.00125, BinaryPrimitives.ReadDoubleLittleEndian(pack.AsSpan(section26, sizeof(double))));
            Assert.Equal(60u, BinaryPrimitives.ReadUInt32LittleEndian(pack.AsSpan(section27 - 4, 4)));
            SimDefSet assets = SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>> { ["missile.simdef"] = pack });
            IrSeekerSpec loaded = assets.Ordnances["missile.simdef"].IrSeeker!;
            Assert.Equal(IrSeekerKind.Gen4Iir, loaded.Kind);
            Assert.Equal(0.04, loaded.FieldOfViewRad);
            Assert.Equal(0.04, loaded.ScanFovRad);
            Assert.Equal(0.00125, loaded.IfovRad);
            Assert.Equal(2.0 * loaded.FieldOfViewRad / 64.0, loaded.IfovRad, 15);
            Assert.Equal(IirCapabilityPresets.ModernWvrIir, loaded.IirCapabilityFlags);
            Assert.Equal(2.4e-8, loaded.NoiseEquivalentIrradianceWm2);
            Assert.Equal(pack, ConfigBaker.Bake(yaml));

            byte[] tampered = (byte[])pack.Clone();
            BinaryPrimitives.WriteDoubleLittleEndian(tampered.AsSpan(section26, sizeof(double)), 0.001);
            Assert.Throws<InvalidDataException>(() => SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>> { ["missile.simdef"] = tampered }));
        }

        // Explicit matching IFOV authoring bakes to the same 24/26/27 pack as the derived form.
        byte[] derived = ConfigBaker.Bake(BuildGen4MissileYaml(extraSeekerYaml: "\n  scan_fov_rad: 0.04"));
        byte[] explicitIfov = ConfigBaker.Bake(BuildGen4MissileYaml(extraSeekerYaml: "\n  scan_fov_rad: 0.04\n  ifov_rad: 0.00125"));
        Assert.Equal(derived, explicitIfov);
    }

    [Fact]
    public void Gen4CloudOccludedEmittingLaserDircmHasZeroEffectOnTheIirFrame()
    {
        Vec3d sensor = new(0.0, 0.0, 5000.0);
        Quatd identity = new(0.0, 0.0, 0.0, 1.0);
        DircmBeam beam = MakeLaserBeam(new Vec3d(2000.0, 0.0, 5000.0), sensor, emitting: true, powerW: 1000.0, divergenceRad: 0.01);
        Assert.True(beam.Emitting);
        Assert.Equal(DircmKind.Laser, beam.Kind);
        var clouds = new CloudVolumeField(2);
        _ = clouds.Add(new Vec3d(900.0, -30.0, 4940.0), new Vec3d(1100.0, 30.0, 5060.0), 5.0e-4);
        var cloudy = new OpticalEnvironment
        {
            Atmosphere = new AtmosphereService(5000.0, ReadOnlySpan<WindKnot>.Empty),
            SunDirectionWorld = new Vec3d(0.0, 0.0, -1.0),
            Clouds = clouds,
        };
        Assert.False(DircmKernel.EvaluateReceiverLink(in beam, sensor, identity, in cloudy, out DircmReceiverLink link));
        Assert.True(link.BlockedByClouds && link.BlockedByAttenuation);

        IrSeekerSpec spec = IrSeekerSpec.Default(IrSeekerKind.Gen4Iir) with { IirCapabilityFlags = IirCapabilityFlags.None };
        var rasterizer = new CpuIirRasterizer();
        var frame = new float[4096];
        float[] Render(OpticalEnvironment renderEnv, DircmBeam[] beams, out Gen4IirState next, out Gen4IirDiagnostics diag)
        {
            Gen4IirState prior = default;
            rasterizer.Rasterize(in spec, in prior, ReadOnlySpan<RadiantPrimitive>.Empty, beams, in renderEnv, sensor, default, identity, 0.5, 1.0 / 30.0, true, true, frame, out next, out diag);
            return (float[])frame.Clone();
        }

        float[] darkCloudy = Render(cloudy, Array.Empty<DircmBeam>(), out Gen4IirState darkState, out _);
        float[] litCloudy = Render(cloudy, new[] { beam }, out Gen4IirState litState, out Gen4IirDiagnostics litDiag);
        Assert.Equal(darkCloudy, litCloudy);
        Assert.Equal(darkState.SaturationFraction, litState.SaturationFraction);
        Assert.Equal(0.0, litDiag.VeilingGlarePeakWm2);
        Assert.Equal(0.0, litDiag.SunGlarePeakWm2);
        Assert.Equal(0.0, litState.SaturationFraction);

        // Counterfactual without the cloud: the same Emitting beam creates a strong saturated halo.
        OpticalEnvironment clear = NightEnvironment();
        float[] darkClear = Render(clear, Array.Empty<DircmBeam>(), out _, out _);
        float[] litClear = Render(clear, new[] { beam }, out Gen4IirState clearLitState, out Gen4IirDiagnostics clearDiag);
        Assert.True(clearDiag.VeilingGlarePeakWm2 > 0.1, $"Clear-sky Emitting laser should create a strong halo, peak={clearDiag.VeilingGlarePeakWm2:E3}.");
        Assert.True(clearLitState.SaturationFraction > 0.60);
        Assert.NotEqual(darkClear, litClear);
    }

    [Fact]
    public void Gen4WorldFullPowerDircmCoastsWithLiveImuInsThenReacquiresAndImuInsJamBreaksLock()
    {
        string targetAirframe = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "synthetic-airframe.yaml")) + "\n" + """
            thermal_source:
              profile: default_aircraft
              afterburner_on: true
            """;
        // 180-degree Z mount puts the parked turret boresight on world -X so the full-power
        // beam engages immediately on a pod at +X of the incoming missile.
        const string podYaml = """
            role: ordnance
            launch_mass_kg: 10.0
            inertia_kgm2: [0.05, 1.0]
            reference:
              area_m2: 0.01
              length_m: 0.5
            aero:
              cx_k_lin: 1.0
              dist_from_cm_to_stab_m: 0.1
              wdk_lin: [0.05, 0.1, 0.1]
              drag_curve:
                - [0.0, 0.3]
                - [1.0, 0.4]
                - [3.0, 0.5]
            sensor_mounts:
              - kind: dircm
                asset: dircm.simdef
                offset_body_m: [0.0, 0.0, 0.0]
                mount_to_body: [0.0, 0.0, 1.0, 0.0]
            """;
        string tempDir = Path.Combine(Path.GetTempPath(), $"skydwell-gen4-dircm-world-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            File.WriteAllBytes(Path.Combine(tempDir, "air.simdef"), ConfigBaker.Bake(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "air.yaml"))));
            File.WriteAllBytes(Path.Combine(tempDir, "airframe.simdef"), ConfigBaker.Bake(targetAirframe));
            File.WriteAllBytes(Path.Combine(tempDir, "pod.simdef"), ConfigBaker.Bake(podYaml));
            File.WriteAllBytes(Path.Combine(tempDir, "dircm.simdef"), ConfigBaker.Bake("""
                role: dircm
                kind: laser
                emission_bands: [mwir_cont]
                power_w: 1000.0
                jitter_sigma_rad: 0.0
                divergence_rad: 0.01
                max_slew_rate_radps: 20.0
                modulation_frequency_hz: 0.0
                """));
            File.WriteAllBytes(Path.Combine(tempDir, "missile.simdef"), ConfigBaker.Bake(BuildGen4MissileYaml(includeMotor: false)));
            SimDefSet assets = SimDef.LoadDirectory(tempDir, ["air.simdef", "airframe.simdef", "pod.simdef", "dircm.simdef", "missile.simdef"]);

            SimWorld Create(out EntityHandle targetOut, out EntityHandle podOut, out EntityHandle missileOut)
            {
                SimWorld world = SimWorld.CreateMultiBody(Dt, 73UL, 24, 256, assets.ConfigSetHash);
                var targetState = new FlightState(new Vec3d(4000.0, 0.0, 5000.0), new Vec3d(200.0, 0.0, 0.0), new Quatd(0.0, 0.0, 0.0, 1.0), default);
                targetOut = world.SpawnAirframe(assets, "airframe.simdef", "air.simdef", null, in targetState);
                world.SetAirframeInput(targetOut, new PlayerInput { ThrottleLin = 0.9 });
                var podState = new OrdnanceState(new Vec3d(2000.0, 50.0, 5000.0), new Vec3d(0.0, 0.0, 0.0), new Quatd(0.0, 0.0, 0.0, 1.0), default, 0.0);
                podOut = world.SpawnOrdnance(assets, "pod.simdef", "air.simdef", in podState);
                var missileState = new OrdnanceState(new Vec3d(0.0, 0.0, 5000.0), new Vec3d(300.0, 0.0, 0.0), new Quatd(0.0, 0.0, 0.0, 1.0), default, 0.0);
                missileOut = world.SpawnOrdnance(assets, "missile.simdef", "air.simdef", in missileState);
                return world;
            }

            static void AimAtMissile(SimWorld world, EntityHandle pod, EntityHandle missile)
            {
                Assert.True(world.TryGetOrdnanceState(pod, out OrdnanceState podState, out _));
                Assert.True(world.TryGetOrdnanceState(missile, out OrdnanceState missileState, out _));
                Vec3d toMissile = Relative(podState.PositionM, missileState.PositionM);
                double range = Math.Sqrt((toMissile.X * toMissile.X) + (toMissile.Y * toMissile.Y) + (toMissile.Z * toMissile.Z));
                Assert.True(range > 1.0);
                var cue = new DircmCue
                {
                    Valid = true,
                    DirectionWorld = new Vec3d(toMissile.X / range, toMissile.Y / range, toMissile.Z / range),
                    RangeM = range,
                    VictimPassband = SpectralBandMask.MwirCont,
                    DomeCosineAlpha = 1.0,
                    CueToken = 21u,
                };
                world.SetDircmCue(pod, in cue);
            }

            // Live ImuIns: full-power halo saturates the FPA, enters a live inertial coast with
            // gimbal slaving and no break, then reacquires the clean target once the cue clears.
            SimWorld live = Create(out _, out EntityHandle livePod, out EntityHandle liveMissile);
            SimWorld.AdvanceSteps(ref live, default, 16, Dt);
            Assert.True(live.TryGetIrSeekerState(liveMissile, out IrSeekerState preSeeker, out IrSeekerDiagnostics preDiag));
            Assert.True(preSeeker.Phase == IrSeekerPhase.Locked && preDiag.Tone, $"Pre-cue seeker must be locked/tone; phase={preSeeker.Phase} tone={preDiag.Tone}.");

            int renderedCoastFrames = 0;
            int renderedAfterRelease = 0;
            bool released = false;
            for (int tick = 0; tick < 100 && renderedAfterRelease < 3; tick++)
            {
                if (!released)
                {
                    AimAtMissile(live, livePod, liveMissile);
                }

                SimWorld.AdvanceSteps(ref live, default, 1, Dt);
                Assert.True(live.TryGetIrSeekerState(liveMissile, out IrSeekerState seeker, out IrSeekerDiagnostics diag));
                if (!diag.FrameUpdated)
                {
                    continue;
                }

                if (!released)
                {
                    if (!diag.SaturationBreak)
                    {
                        Assert.Equal(IrSeekerPhase.Locked, seeker.Phase);
                        Assert.False(diag.InertialCoasting);
                        continue;
                    }

                    Assert.True(diag.SaturationFraction > 0.60, $"Rendered frame {tick}: full-power halo must saturate >60%, sat={diag.SaturationFraction:F3}.");
                    if (renderedCoastFrames == 0)
                    {
                        Assert.True(diag.InertialCoastBySaturation && !diag.InertialCoastByNcc, $"Rendered frame {tick}: saturation must win the coast entry.");
                    }
                    else
                    {
                        Assert.False(diag.InertialCoastBySaturation || diag.InertialCoastByNcc, $"Rendered frame {tick}: continued coast must not report a fresh entry.");
                    }

                    Assert.True(diag.InertialCoasting && diag.GimbalSlavingActive, $"Rendered frame {tick}: live coast must hold slaving active.");
                    Assert.Equal(IrSeekerPhase.Coasting, seeker.Phase);
                    Assert.True(diag.Tone);
                    Assert.True(diag.AgcActive && diag.AgcGainLin < 0.5, $"AGC must compress the saturating halo, gain={diag.AgcGainLin:F3}.");
                    Assert.True(diag.VeilingGlarePeakWm2 > 0.1, $"Physical causal halo peak must be strong, peak={diag.VeilingGlarePeakWm2:E3}.");
                    Assert.Equal(1u, seeker.Iir.CoastTriggerCount);
                    Assert.Equal(0u, seeker.Iir.BreakLockCount);
                    Assert.True(live.TryGetDircmBeam(livePod, out DircmBeam beam));
                    Assert.True(beam.Emitting && beam.PowerW >= 1000.0, $"Pod must emit the full-power beam, emitting={beam.Emitting} power={beam.PowerW}.");
                    renderedCoastFrames++;
                    if (renderedCoastFrames == 3)
                    {
                        live.ClearDircmCue(livePod);
                        released = true;
                    }
                }
                else
                {
                    renderedAfterRelease++;
                    Assert.Equal(IrSeekerPhase.Locked, seeker.Phase);
                    Assert.True(diag.Tone, $"Rendered frame {tick}: clean target must reacquire with tone.");
                    Assert.False(diag.InertialCoasting);
                    Assert.False(diag.GimbalSlavingActive);
                    Assert.False(diag.AgcActive);
                    Assert.Equal(1u, seeker.Iir.CoastTriggerCount);
                    Assert.Equal(0u, seeker.Iir.BreakLockCount);
                    Assert.InRange(diag.TargetCentroidU, 29.0, 35.0);
                    Assert.InRange(diag.TargetCentroidV, 29.0, 35.0);
                }
            }

            Assert.Equal(3, renderedCoastFrames);
            Assert.True(released);
            Assert.Equal(3, renderedAfterRelease);
            Assert.True(live.TryGetIrSeekerState(liveMissile, out IrSeekerState finalSeeker, out IrSeekerDiagnostics finalDiag));
            Assert.Equal(IrSeekerPhase.Locked, finalSeeker.Phase);
            Assert.True(finalDiag.Tone);
            Assert.False(finalDiag.InertialCoasting);
            Assert.Equal(1u, finalSeeker.Iir.CoastTriggerCount);
            Assert.Equal(0u, finalSeeker.Iir.BreakLockCount);

            // Counterfactual: identical world/beam, but the missile's ImuIns is jammed. Coast is
            // unauthorized, so the same saturating rendered frame breaks lock immediately.
            SimWorld jammed = Create(out _, out EntityHandle jamPod, out EntityHandle jamMissile);
            SimWorld.AdvanceSteps(ref jammed, default, 16, Dt);
            Assert.True(jammed.TryGetIrSeekerState(jamMissile, out IrSeekerState jamPre, out _));
            Assert.Equal(IrSeekerPhase.Locked, jamPre.Phase);
            jammed.SetOrdnanceNavJammedMask(jamMissile, NavSensorMask.ImuIns);
            Assert.True(jammed.TryGetOrdnanceState(jamMissile, out _, out OrdnanceGuidanceState jamGuidance));
            Assert.Equal((ushort)NavSensorMask.ImuIns, jamGuidance.JammedMask);
            Assert.False((jamGuidance.ActiveNavSensors & NavSensorMask.ImuIns) != 0, "ImuIns must be removed from active nav sensors.");

            bool sawImmediateBreak = false;
            for (int tick = 0; tick < 24 && !sawImmediateBreak; tick++)
            {
                AimAtMissile(jammed, jamPod, jamMissile);
                SimWorld.AdvanceSteps(ref jammed, default, 1, Dt);
                Assert.True(jammed.TryGetIrSeekerState(jamMissile, out IrSeekerState jamSeeker, out IrSeekerDiagnostics jamDiag));
                if (!jamDiag.FrameUpdated || !jamDiag.SaturationBreak)
                {
                    continue;
                }

                sawImmediateBreak = true;
                Assert.True(jamDiag.SaturationFraction > 0.60);
                Assert.Equal(IrSeekerPhase.Lost, jamSeeker.Phase);
                Assert.False(jamDiag.Tone);
                Assert.False(jamDiag.InertialCoasting);
                Assert.False(jamDiag.InertialCoastBySaturation);
                Assert.False(jamDiag.GimbalSlavingActive);
                Assert.Equal(0u, jamSeeker.Iir.CoastTriggerCount);
                Assert.True(jamSeeker.Iir.BreakLockCount >= 1u, $"ImuIns-jammed saturation must increment BreakLockCount, got {jamSeeker.Iir.BreakLockCount}.");
                Assert.True(jammed.TryGetDircmBeam(jamPod, out DircmBeam jamBeam));
                Assert.True(jamBeam.Emitting && jamBeam.PowerW >= 1000.0);
            }

            Assert.True(sawImmediateBreak, "ImuIns-jammed seeker never observed the saturating rendered frame.");
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void Gen4CadenceSkippedLosRateTracksConstantAngularRateAcrossPeriods()
    {
        OpticalEnvironment env = NightEnvironment();
        Vec3d sensor = new(0.0, 0.0, 5000.0);
        Quatd identity = new(0.0, 0.0, 0.0, 1.0);
        IrSeekerSpec spec = IrSeekerSpec.Default(IrSeekerKind.Gen4Iir);
        const double range = 1500.0;
        const double trueRateRadps = 0.05;
        const int renderedFrames = 15;
        var beams = Array.Empty<DircmBeam>();

        static IrSeekerState Run(IrSeekerSpec spec, OpticalEnvironment env, Vec3d sensor, Quatd identity, DircmBeam[] beams, double dt, double range, double trueRateRadps, int renderedFrames)
        {
            IrSeekerState state = default;
            var scene = new RadiantPrimitive[1];
            int tick = 0;
            while (state.Iir.FrameCount < (ulong)renderedFrames && tick < 10000)
            {
                double time = tick * dt;
                double theta = trueRateRadps * time;
                scene[0] = MakePrimitive(new Vec3d(range * Math.Cos(theta), range * Math.Sin(theta), 5000.0), 20.0, 1000.0);
                _ = EvalTick(spec, ref state, scene, beams, env, sensor, default, identity, time, dt, out _, out _);
                tick++;
            }

            return state;
        }

        IrSeekerState period1 = Run(spec, env, sensor, identity, beams, 1.0 / 30.0, range, trueRateRadps, renderedFrames);
        IrSeekerState period4 = Run(spec, env, sensor, identity, beams, 1.0 / 120.0, range, trueRateRadps, renderedFrames);
        IrSeekerState period7 = Run(spec, env, sensor, identity, beams, 1.0 / 210.0, range, trueRateRadps, renderedFrames);
        foreach ((string label, IrSeekerState state, int period) in new[] { ("period1", period1, 1), ("period4", period4, 4), ("period7", period7, 7) })
        {
            Assert.Equal((ulong)renderedFrames, state.Iir.FrameCount);
            Assert.Equal(period, state.Iir.CadencePeriodTicks);
            Assert.Equal(IrSeekerPhase.Locked, state.Phase);
            Assert.Equal(0u, state.Iir.BreakLockCount);
            Assert.True(double.IsFinite(state.Iir.SimTimeS) && Math.Abs(state.Iir.SimTimeS - (14.0 / 30.0)) < 1e-12, $"{label}: rendered epoch mismatch {state.Iir.SimTimeS:R}.");
            Vec3d rate = state.Iir.LosRateWorldRadps;
            Assert.True(double.IsFinite(rate.X) && double.IsFinite(rate.Y) && double.IsFinite(rate.Z));
            // Rotation is about world +Z: u x (omega x u) = omega for u perpendicular to Z.
            double magnitude = Math.Sqrt((rate.X * rate.X) + (rate.Y * rate.Y) + (rate.Z * rate.Z));
            Assert.InRange(magnitude, trueRateRadps * 0.97, trueRateRadps * 1.03);
            Assert.InRange(rate.Z, trueRateRadps * 0.97, trueRateRadps * 1.03);
            Assert.InRange(Math.Abs(rate.X), 0.0, trueRateRadps * 0.03);
            Assert.InRange(Math.Abs(rate.Y), 0.0, trueRateRadps * 0.03);
            Console.WriteLine($"GEN4_CADENCE_RATE {label} period={period} rate=({rate.X.ToString("E3", CultureInfo.InvariantCulture)},{rate.Y.ToString("E3", CultureInfo.InvariantCulture)},{rate.Z.ToString("E6", CultureInfo.InvariantCulture)})");
        }

        Assert.True(AngleRad(period4.Iir.LosRateWorldRadps, period1.Iir.LosRateWorldRadps) < 0.002, $"Period-4 rate {period4.Iir.LosRateWorldRadps} diverged from every-tick period-1 rate {period1.Iir.LosRateWorldRadps}.");
        Assert.True(AngleRad(period7.Iir.LosRateWorldRadps, period1.Iir.LosRateWorldRadps) < 0.002, $"Period-7 rate {period7.Iir.LosRateWorldRadps} diverged from every-tick period-1 rate {period1.Iir.LosRateWorldRadps}.");
    }

    [Fact]
    public void Gen4AgcReadNoiseIsFixedInOutputDomainNotDividedByGain()
    {
        IrSeekerSpec spec = IrSeekerSpec.Default(IrSeekerKind.Gen4Iir) with
        {
            IirCapabilityFlags = IirCapabilityFlags.AgcIntegrationControl,
            MwirBlipNoiseCoefficientWm2 = 0.0,
        };
        OpticalEnvironment env = NightEnvironment();
        Vec3d sensor = new(0.0, 0.0, 5000.0);
        Quatd identity = new(0.0, 0.0, 0.0, 1.0);
        // A large resolved hot disk fills the central FPA region uniformly; its pre-noise peak
        // exceeds E_sat so AGC compresses the whole central plateau by the same gain.
        RadiantPrimitive hotPlate = MakePrimitive(new Vec3d(1000.0, 0.0, 5000.0), 300.0, 4.0e6, opaque: true);
        var rasterizer = new CpuIirRasterizer();
        var frame = new float[4096];
        var samples = new double[1024];
        double gain = 0.0;
        double peak = 0.0;
        for (int i = 0; i < samples.Length; i++)
        {
            Gen4IirState prior = Gen4IirKernel.InitializeState(spec, (ulong)(i + 1));
            rasterizer.Rasterize(in spec, in prior, new[] { hotPlate }, ReadOnlySpan<DircmBeam>.Empty, in env, sensor, default, identity, 0.0, 1.0 / 30.0, true, true, frame, out Gen4IirState next, out Gen4IirDiagnostics diag);
            if (i == 0)
            {
                gain = diag.AgcGainLin;
                peak = diag.FramePeakFluxWm2;
                Assert.True(diag.AgcActive && gain > 0.02 && gain < 0.5, $"AGC must be active with non-floor compression, active={diag.AgcActive} gain={gain:F4} peak={peak:E3}.");
                Assert.True(peak > spec.SaturationIrradianceWm2);
                Assert.True(diag.SaturationFraction < 0.01, $"Compressed plateau must sit below E_sat, sat={diag.SaturationFraction:F4}.");
                Assert.True(next.SaturationFraction < 0.01);
            }

            samples[i] = frame[(32 * 64) + 32];
        }

        double mean = 0.0;
        foreach (double sample in samples)
        {
            mean += sample;
        }

        mean /= samples.Length;
        double variance = 0.0;
        foreach (double sample in samples)
        {
            double d = sample - mean;
            variance += d * d;
        }

        double sigma = Math.Sqrt(variance / (samples.Length - 1));
        double expectedSigma = spec.NoiseEquivalentIrradianceWm2; // BLIP coefficient is zero in this fixture.
        double oldDoubleScaledSigma = expectedSigma / gain;
        Console.WriteLine($"GEN4_AGC_NOISE gain={gain.ToString("F4", CultureInfo.InvariantCulture)} mean={mean.ToString("E4", CultureInfo.InvariantCulture)} sigma={sigma.ToString("E4", CultureInfo.InvariantCulture)} expectedReadSigma={expectedSigma.ToString("E4", CultureInfo.InvariantCulture)} oldDoubleScaledSigma={oldDoubleScaledSigma.ToString("E4", CultureInfo.InvariantCulture)}");
        Assert.InRange(sigma / expectedSigma, 0.90, 1.10);
        Assert.True(sigma < oldDoubleScaledSigma * 0.25, $"Measured read noise {sigma:E3} is close to the old double-scaled NEI/gain={oldDoubleScaledSigma:E3}.");
        Assert.InRange(mean, peak * gain * 0.99, peak * gain * 1.01);
    }

    [Fact]
    public void Gen4ZeroLengthTickRendersWithoutAdvancingTimeOrProducingNonFiniteState()
    {
        IrSeekerSpec spec = IrSeekerSpec.Default(IrSeekerKind.Gen4Iir);
        OpticalEnvironment env = NightEnvironment();
        Vec3d sensor = new(0.0, 0.0, 5000.0);
        Quatd identity = new(0.0, 0.0, 0.0, 1.0);
        var scene = new[] { MakePrimitive(new Vec3d(1500.0, 0.0, 5000.0), 20.0, 1000.0) };
        var beams = Array.Empty<DircmBeam>();

        // Mixed-dt transition: a period-4 state just rendered has three ticks pending, and one
        // skipped tick leaves two pending. A following dt == 0 call must still render immediately
        // (not inherit the pending skip count), and must not advance simulation time.
        const double positiveDt = 1.0 / 120.0;
        IrSeekerState mixed = default;
        _ = EvalTick(spec, ref mixed, scene, beams, env, sensor, default, identity, 0.0, positiveDt, out _, out IrSeekerDiagnostics firstDiag);
        Assert.True(firstDiag.FrameUpdated);
        Assert.Equal(1ul, mixed.Iir.FrameCount);
        Assert.Equal(3, mixed.Iir.CadenceTicksRemaining);
        _ = EvalTick(spec, ref mixed, scene, beams, env, sensor, default, identity, positiveDt, positiveDt, out _, out IrSeekerDiagnostics skipDiag);
        Assert.False(skipDiag.FrameUpdated);
        Assert.Equal(1ul, mixed.Iir.FrameCount);
        Assert.Equal(2, mixed.Iir.CadenceTicksRemaining);
        Assert.Equal(positiveDt, mixed.SimTimeS);
        _ = EvalTick(spec, ref mixed, scene, beams, env, sensor, default, identity, positiveDt, 0.0, out _, out IrSeekerDiagnostics zeroAfterSkipDiag);
        Assert.True(zeroAfterSkipDiag.FrameUpdated, "dt == 0 must force a render even with a pending FOV cadence skip.");
        Assert.Equal(2ul, mixed.Iir.FrameCount);
        Assert.Equal(3ul, mixed.TickCount);
        Assert.Equal(positiveDt, mixed.SimTimeS);
        Assert.Equal(0.0, mixed.LastDtS);
        Assert.Equal(1, mixed.Iir.CadencePeriodTicks);
        Assert.Equal(0, mixed.Iir.CadenceTicksRemaining);
        Gen4IirKernel.ValidateState(in mixed, in spec);

        IrSeekerState state = default;
        for (int t = 0; t < 5; t++)
        {
            _ = EvalTick(spec, ref state, scene, beams, env, sensor, default, identity, 0.0, 0.0, out OrdnanceTrackEstimate estimate, out IrSeekerDiagnostics diag);
            Assert.Equal((ulong)(t + 1), state.Iir.FrameCount);
            Assert.Equal((ulong)(t + 1), state.TickCount);
            Assert.Equal(0.0, state.SimTimeS);
            Assert.Equal(0.0, state.LastDtS);
            Assert.Equal(0.0, state.Iir.LockTimeS);
            Assert.Equal(1, state.Iir.CadencePeriodTicks);
            Assert.Equal(0, state.Iir.CadenceTicksRemaining);
            Assert.True(diag.FrameUpdated);
            Assert.True(double.IsFinite(diag.OpticalTgoS) && double.IsFinite(diag.ClosingSpeedMps) && double.IsFinite(diag.Ncc));
            Assert.True(double.IsFinite(estimate.ClosingSpeedMps) && double.IsFinite(estimate.EstimatedTimeToGoS));
            Assert.False(diag.OpticalTgoValid && diag.OpticalTgoS <= 0.0);
            Assert.True(state.Iir.LastCentroidU >= -0.5 && state.Iir.LastCentroidU <= 63.5);
            Gen4IirKernel.ValidateState(in state, in spec);
        }

        Assert.Equal(IrSeekerPhase.Locked, state.Phase);
        Assert.Equal(0u, state.Iir.BreakLockCount);
        Assert.Equal(0.0, state.Iir.OpticalTgoS);
        Assert.False(state.Iir.OpticalTgoValid);
        Assert.Equal(0.0, state.Iir.PixelVelU);
        Assert.Equal(0.0, state.Iir.PixelVelV);
        Assert.True(state.Iir.ThetaFilterInitialized && state.Iir.ResolvedRegime);
    }

    private static string BuildGen4MissileYaml(string extraGuidanceYaml = "", string extraSeekerYaml = "", bool includeMotor = true)
    {
        var inv = CultureInfo.InvariantCulture;
        string extraGuidance = extraGuidanceYaml.Length == 0 ? string.Empty : "\n" + extraGuidanceYaml.TrimStart('\n');
        string extraSeeker = extraSeekerYaml.Length == 0 ? string.Empty : "\n" + extraSeekerYaml.TrimStart('\n');
        string presetLine = extraSeekerYaml.Contains("capability_preset", StringComparison.Ordinal) || extraSeekerYaml.Contains("iir_capabilities", StringComparison.Ordinal)
            ? string.Empty
            : "\n  capability_preset: modern_wvr_iir";
        string motor = includeMotor ? MotorYaml() + "\n" : string.Empty;
        return $"""
            role: ordnance
            launch_mass_kg: 85.0
            inertia_kgm2: [0.25, 42.0]
            reference:
              area_m2: 0.0127
              length_m: 2.87
            aero:
              cx_k_lin: 1.0
              dist_from_cm_to_stab_m: 0.25
              wdk_lin: [0.1, 0.2, 0.2]
              drag_curve:
                - [0.0, 0.25]
                - [0.8, 0.28]
                - [1.2, 0.65]
                - [3.0, 0.42]
            {motor}
            guidance:
              midcourse_hz: 0.0
              terminal_hz: 0.0
              pn_gain: 4.0
              apn_gain: 2.0
              cn_alpha_per_rad: 24.0
              cn_max: 10.0
              induced_drag_k: 0.03
              fin_cn_per_rad: 6.0
              fin_arm_m: 1.1
              fin_max_rad: 0.35
              fin_rate_radps: 8.0
              tvc_max_rad: 0.2
              tvc_rate_radps: 8.0
              tvc_arm_m: 1.3
              max_accel_mps2: 400.0
              max_aoa_rad: 0.45
              max_rate_radps: 6.0
              handoff_cone_rad: 1.0471975511965976
              rate_kp: 12.0
              aoa_kp: 5.0
              guidance_computer: digital_hybrid_gnc
              closing_speed_source: ins_or_optical_expansion
              nominal_closing_speed_mps: 520.0
              nav_sensors: [imu_ins, vertical_reference, roll_rate_damper]{extraGuidance}
            ir_seeker:
              kind: gen4_iir{presetLine}{extraSeeker}
            """;
    }

    private static SimDefSet LoadClosedLoopAssets(string extraGuidanceYaml = "", string extraSeekerYaml = "")
    {
        string airYaml = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "air.yaml"));
        return SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>>
        {
            ["air.simdef"] = ConfigBaker.Bake(airYaml),
            ["airframe_ab.simdef"] = ConfigBaker.Bake(BuildTargetThermalAirframeYaml(afterburner: true)),
            ["airframe_mil.simdef"] = ConfigBaker.Bake(BuildTargetThermalAirframeYaml(afterburner: false)),
            ["missile.simdef"] = ConfigBaker.Bake(BuildGen4MissileYaml(extraGuidanceYaml, extraSeekerYaml)),
            [MtvFlareKey] = ConfigBaker.Bake(BuildThermalFlareYaml(400.0, 246.0, 0.0, 100.0)),
            [SpectralFlareKey] = ConfigBaker.Bake(BuildThermalFlareYaml(65.0, 80.0, 600.0, 80.0)),
        });
    }

    private static SimWorld CreateClosedLoopWorld(
        SimDefSet assets,
        bool afterburning,
        double launchRangeM,
        out EntityHandle target,
        out EntityHandle missile,
        bool hasWarhead = true,
        ulong seed = ClosedLoopSeed)
    {
        SimWorld world = SimWorld.CreateMultiBody(Dt, seed, 24, 256, assets.ConfigSetHash);
        var targetState = new FlightState(
            new Vec3d(launchRangeM, 0.0, ClosedLoopAltitudeM),
            new Vec3d(ClosedLoopTargetSpeedMps, 0.0, 0.0),
            new Quatd(0.0, 0.0, 0.0, 1.0),
            default);
        target = world.SpawnAirframe(assets, afterburning ? "airframe_ab.simdef" : "airframe_mil.simdef", "air.simdef", null, in targetState);
        world.SetAirframeInput(target, new PlayerInput { ThrottleLin = ClosedLoopTargetThrottle });
        var missileState = new OrdnanceState(
            new Vec3d(0.0, 0.0, ClosedLoopAltitudeM),
            new Vec3d(ClosedLoopMissileSpeedMps, 0.0, 0.0),
            new Quatd(0.0, 0.0, 0.0, 1.0),
            default,
            0.0);
        var warhead = new WarheadParameters(0.2, ProximityRadiusM, 0.7, 5.0, 100.0, 2.0);
        missile = world.SpawnOrdnance(assets, "missile.simdef", "air.simdef", in missileState, warhead: in warhead, hasWarhead: hasWarhead, faction: 1);
        return world;
    }

    private static ClosedLoopFlight RunClosedLoopFlight(
        SimDefSet assets,
        bool afterburning,
        int maxSteps = 1200,
        double launchRangeM = ClosedLoopLaunchRangeM,
        bool hasWarhead = true,
        string? flareKey = null,
        int flareCount = 0,
        double flareTriggerRangeM = 0.0,
        double ejectionY = 0.0,
        double ejectionZ = 0.0,
        double releaseSpanS = 0.08)
    {
        var result = new ClosedLoopFlight();
        SimWorld world = CreateClosedLoopWorld(assets, afterburning, launchRangeM, out EntityHandle target, out EntityHandle missile, hasWarhead);
        for (int step = 0; step < maxSteps; step++)
        {
            OrdnanceState prevMissile = default;
            FlightState prevTarget = default;
            bool havePrevPair = world.Entities.IsAlive(missile) && world.Entities.IsAlive(target) &&
                world.TryGetOrdnanceState(missile, out prevMissile, out _) &&
                world.TryGetAirframeState(target, out prevTarget, out _);
            Vec3d prevRel = havePrevPair ? Relative(prevMissile.PositionM, prevTarget.PositionM) : default;
            bool haveSeeker = false;
            IrSeekerState seekerState = default;
            IrSeekerDiagnostics seekerDiag = default;
            if (flareKey is not null && flareCount > 0 && result.FlareReleaseStep < 0 &&
                havePrevPair && DistanceM(prevMissile.PositionM, prevTarget.PositionM) <= flareTriggerRangeM)
            {
                int spawned = world.DispenseFlare(
                    assets,
                    flareKey,
                    "air.simdef",
                    target,
                    out _,
                    flareCount: flareCount,
                    releaseSpanS: releaseSpanS,
                    ejectionVelocityBodyMps: new Vec3d(0.0, ejectionY, ejectionZ));
                result.FlaresDispensed += spawned;
                result.FlareReleaseStep = step;
                var releaseEvents = new CausalEvent[16];
                _ = world.Events.Drain(releaseEvents);
            }

            SimWorld.AdvanceSteps(ref world, default, 1, Dt);
            result.Steps = step + 1;
            bool haveMissileState = world.TryGetOrdnanceState(missile, out OrdnanceState missileState, out OrdnanceGuidanceState guidanceState);
            bool haveTargetState = world.TryGetAirframeState(target, out FlightState targetState, out SubsystemKills targetKills);
            if (haveTargetState && (targetKills & SubsystemKills.AirframeDestroyed) != 0)
            {
                result.TargetDestroyed = true;
            }

            if (haveMissileState)
            {
                result.MaxAbsCmdRateRadps = Math.Max(result.MaxAbsCmdRateRadps, Math.Max(Math.Abs(guidanceState.CmdRatePitchRadps), Math.Abs(guidanceState.CmdRateYawRadps)));
                result.MaxAbsMissileVelocityY = Math.Max(result.MaxAbsMissileVelocityY, Math.Abs(missileState.VelocityMps.Y));
            }

            haveSeeker = world.TryGetIrSeekerState(missile, out seekerState, out seekerDiag);
            if (haveSeeker)
            {
                result.FinalPhase = seekerState.Phase;
                result.FinalTone = seekerDiag.Tone;
                result.EverTone |= seekerDiag.Tone;
                result.EverLocked |= seekerState.Phase == IrSeekerPhase.Locked;
                result.EverLost |= seekerState.Phase == IrSeekerPhase.Lost;
                result.EverCoasting |= seekerDiag.IrccmCoasting || seekerState.Phase == IrSeekerPhase.Coasting;
                result.EverNccCoast |= seekerDiag.InertialCoastByNcc;
                result.EverSaturationCoast |= seekerDiag.InertialCoastBySaturation;
                result.EverGimbalSlaving |= seekerDiag.GimbalSlavingActive;
                result.EverResolved |= seekerDiag.ResolvedRegime;
                result.MaxCoastTriggerCount = Math.Max(result.MaxCoastTriggerCount, checked((int)seekerState.CoastTriggerCount));
                result.MaxBreakLockCount = Math.Max(result.MaxBreakLockCount, checked((int)seekerState.Iir.BreakLockCount));
                result.MaxFrameCount = Math.Max(result.MaxFrameCount, checked((int)seekerState.Iir.FrameCount));
                result.EverOpticalTgo |= seekerState.Iir.OpticalTgoValid;
                result.EverOpticalClosure |= seekerDiag.ClosingSpeedSource == ClosingSpeedSource.InsOrOpticalExpansion;
                if (seekerState.Phase == IrSeekerPhase.Locked && result.FirstLockStep < 0)
                {
                    result.FirstLockStep = result.Steps;
                }

                if (seekerState.Phase == IrSeekerPhase.Lost && result.FirstLostStep < 0)
                {
                    result.FirstLostStep = result.Steps;
                }

            }

            if (haveMissileState && haveTargetState)
            {
                double distance = DistanceM(missileState.PositionM, targetState.PositionM);
                result.MinDistanceM = Math.Min(result.MinDistanceM, distance);
                if (havePrevPair)
                {
                    Vec3d relNow = Relative(missileState.PositionM, targetState.PositionM);
                    result.MinSweptCpaM = Math.Min(result.MinSweptCpaM, SweptSegmentDistanceM(prevRel, relNow));
                }

                if (haveSeeker && distance > 1e-9 && seekerDiag.Tone)
                {
                    Vec3d toTarget = Relative(targetState.PositionM, missileState.PositionM);
                    double trackErrorDeg = AngleRad(seekerState.LosDirWorld, toTarget) * 180.0 / Math.PI;
                    result.MaxTrackVsTargetDeg = Math.Max(result.MaxTrackVsTargetDeg, trackErrorDeg);
                }
            }

            if (result.TargetDestroyed || !world.Entities.IsAlive(missile) || !world.Entities.IsAlive(target))
            {
                break;
            }
        }

        result.MissileAliveAtEnd = world.Entities.IsAlive(missile);
        result.TargetAliveAtEnd = world.Entities.IsAlive(target);
        var events = new CausalEvent[512];
        int eventCount = world.Events.Drain(events);
        for (int e = 0; e < eventCount; e++)
        {
            CausalEvent evt = events[e];
            if (evt.Target != target)
            {
                continue;
            }

            if (evt.Code == EventCode.FuzeTriggered)
            {
                result.SawFuzeTriggered = true;
                result.SawDirectImpact |= evt.Reason == ReasonCode.DirectImpact;
                result.SawSweptCpaReason |= evt.Reason == ReasonCode.SweptCpa;
            }
            else if (evt.Code == EventCode.EntityDestroyed)
            {
                result.SawEntityDestroyedTarget = true;
            }
        }

        return result;
    }

    private static Vec3d Relative(Vec3d missilePos, Vec3d targetPos) => new(targetPos.X - missilePos.X, targetPos.Y - missilePos.Y, targetPos.Z - missilePos.Z);

    private static double DistanceM(Vec3d a, Vec3d b)
    {
        double dx = a.X - b.X;
        double dy = a.Y - b.Y;
        double dz = a.Z - b.Z;
        return Math.Sqrt((dx * dx) + (dy * dy) + (dz * dz));
    }

    private static double SweptSegmentDistanceM(Vec3d a, Vec3d b)
    {
        // Relative(missile, target) is target - missile, so the displacement from
        // the prior relative position a to the current one b is Relative(a, b).
        Vec3d segment = Relative(a, b);
        double lengthSq = (segment.X * segment.X) + (segment.Y * segment.Y) + (segment.Z * segment.Z);
        double s = lengthSq > 1e-18 ? Math.Clamp(-((a.X * segment.X) + (a.Y * segment.Y) + (a.Z * segment.Z)) / lengthSq, 0.0, 1.0) : 0.0;
        return DistanceM(new Vec3d(a.X + (segment.X * s), a.Y + (segment.Y * s), a.Z + (segment.Z * s)), default);
    }

    private static double AngleRad(Vec3d a, Vec3d b)
    {
        double la = Math.Sqrt((a.X * a.X) + (a.Y * a.Y) + (a.Z * a.Z));
        double lb = Math.Sqrt((b.X * b.X) + (b.Y * b.Y) + (b.Z * b.Z));
        if (!(la > 1e-12) || !(lb > 1e-12))
        {
            return 0.0;
        }

        return Math.Acos(Math.Clamp(((a.X * b.X) + (a.Y * b.Y) + (a.Z * b.Z)) / (la * lb), -1.0, 1.0));
    }

    private static string Describe(ClosedLoopFlight f) =>
        $"steps={f.Steps} firstLock={f.FirstLockStep} firstLost={f.FirstLostStep} everTone={f.EverTone} everLocked={f.EverLocked} everLost={f.EverLost} everCoast={f.EverCoasting} nccCoast={f.EverNccCoast} satCoast={f.EverSaturationCoast} slaving={f.EverGimbalSlaving} coastTrig={f.MaxCoastTriggerCount} break={f.MaxBreakLockCount} frames={f.MaxFrameCount} minDist={f.MinDistanceM:F2} sweptCpa={f.MinSweptCpaM:F2} flares={f.FlaresDispensed}@{f.FlareReleaseStep} fuze={f.SawFuzeTriggered} destroyed={f.SawEntityDestroyedTarget} targetDestroyed={f.TargetDestroyed} final={f.FinalPhase}/{f.FinalTone} tgo={f.EverOpticalTgo} closure={f.EverOpticalClosure} resolved={f.EverResolved} maxCmd={f.MaxAbsCmdRateRadps:F2}";

    private static int FindSectionPayloadOffset(byte[] pack, ushort sectionId)
    {
        int offset = SimDef.HeaderSize;
        ushort count = BinaryPrimitives.ReadUInt16LittleEndian(pack.AsSpan(14, 2));
        for (int i = 0; i < count; i++)
        {
            ushort id = BinaryPrimitives.ReadUInt16LittleEndian(pack.AsSpan(offset, 2));
            uint length = BinaryPrimitives.ReadUInt32LittleEndian(pack.AsSpan(offset + 8, 4));
            if (id == sectionId)
            {
                return offset + SimDef.SectionHeaderSize;
            }

            offset += SimDef.SectionHeaderSize + checked((int)length);
        }

        return -1;
    }

    private static byte[] WorldHash(SimWorld world)
    {
        byte[] hash = new byte[32];
        SimWorld.ComputeStateHash(in world, hash);
        return hash;
    }

    private static void AssertGen4ActiveParity(
        SimWorld source,
        SimWorld other,
        EntityHandle missile,
        EntityHandle target,
        List<EntityHandle> flares,
        string label)
    {
        Assert.True(source.TryGetIrSeekerState(missile, out IrSeekerState sourceSeeker, out IrSeekerDiagnostics sourceDiag), label + ": source Gen4 seeker missing.");
        Assert.True(other.TryGetIrSeekerState(missile, out IrSeekerState otherSeeker, out IrSeekerDiagnostics otherDiag), label + ": copy Gen4 seeker missing.");
        Assert.Equal(sourceSeeker, otherSeeker);
        Assert.Equal(sourceDiag, otherDiag);
        Assert.Equal(sourceSeeker.Iir.Template, otherSeeker.Iir.Template);
        Assert.Equal(sourceSeeker.Iir.Tracks, otherSeeker.Iir.Tracks);
        Assert.Equal(sourceSeeker.Iir.NoiseState0, otherSeeker.Iir.NoiseState0);
        Assert.Equal(sourceSeeker.Iir.NoiseState1, otherSeeker.Iir.NoiseState1);
        Assert.Equal(source.GetOrdnanceTrackForTest(missile), other.GetOrdnanceTrackForTest(missile));
        Assert.True(source.TryGetOrdnanceState(missile, out OrdnanceState sourceOrdnance, out OrdnanceGuidanceState sourceGuidance));
        Assert.True(other.TryGetOrdnanceState(missile, out OrdnanceState otherOrdnance, out OrdnanceGuidanceState otherGuidance));
        Assert.Equal(sourceOrdnance, otherOrdnance);
        Assert.Equal(sourceGuidance, otherGuidance);
        Assert.True(source.TryGetAirframeState(target, out FlightState sourceTarget, out SubsystemKills sourceKills));
        Assert.True(other.TryGetAirframeState(target, out FlightState otherTarget, out SubsystemKills otherKills));
        Assert.Equal(sourceTarget, otherTarget);
        Assert.Equal(sourceKills, otherKills);
        foreach (EntityHandle flare in flares)
        {
            Assert.True(source.TryGetBallisticState(flare, out BallisticState sourceFlare));
            Assert.True(other.TryGetBallisticState(flare, out BallisticState otherFlare));
            Assert.Equal(sourceFlare, otherFlare);
        }
    }

    [Fact]
    public void DualBandTogglePreservesBitIdenticalBand1NoiseAndRngState()
    {
        IrSeekerSpec baseSpec = IrSeekerSpec.Default(IrSeekerKind.Gen4Iir);
        IrSeekerSpec withDualBand = baseSpec with { IirCapabilityFlags = baseSpec.IirCapabilityFlags | IirCapabilityFlags.DualBandSpectralGate };
        IrSeekerSpec withoutDualBand = baseSpec with { IirCapabilityFlags = baseSpec.IirCapabilityFlags & ~IirCapabilityFlags.DualBandSpectralGate };
        OpticalEnvironment env = NightEnvironment();
        Quatd identity = new(0.0, 0.0, 0.0, 1.0);
        const double dt = 1.0 / 30.0;
        var primitives = new RadiantPrimitive[1];
        var noBeams = Array.Empty<DircmBeam>();
        IrSeekerState stateOn = default;
        IrSeekerState stateOff = default;

        for (int t = 0; t < 20; t++)
        {
            double time = t * dt;
            Vec3d sensorPos = new(0.0, 0.0, 5000.0);
            Vec3d targetPos = new(2500.0 - (400.0 * time), 12.0, 5000.0);
            primitives[0] = MakePrimitive(targetPos, 15.0, 1200.0);
            EvalTick(withDualBand, ref stateOn, primitives, noBeams, env, sensorPos, default, identity, time, dt, out _, out IrSeekerDiagnostics diagOn, noiseSeed: 12345UL);
            EvalTick(withoutDualBand, ref stateOff, primitives, noBeams, env, sensorPos, default, identity, time, dt, out _, out IrSeekerDiagnostics diagOff, noiseSeed: 12345UL);

            Assert.Equal(stateOff.Iir.NoiseState0, stateOn.Iir.NoiseState0);
            Assert.Equal(stateOff.Iir.NoiseState1, stateOn.Iir.NoiseState1);
            Assert.Equal(diagOff.FramePeakFluxWm2, diagOn.FramePeakFluxWm2);
            Assert.Equal(diagOff.MaxBlobPeakWm2, diagOn.MaxBlobPeakWm2);
            Assert.Equal(diagOff.MaxBlobSnr, diagOn.MaxBlobSnr);
            Assert.Equal(diagOff.TargetCentroidU, diagOn.TargetCentroidU);
            Assert.Equal(diagOff.TargetCentroidV, diagOn.TargetCentroidV);
        }
    }

    [Fact]
    public void NccTemplateAdaptationFreezesOnUnresolvedAndCompetingBlob()
    {
        IrSeekerSpec spec = IrSeekerSpec.Default(IrSeekerKind.Gen4Iir);
        OpticalEnvironment env = NightEnvironment();
        Quatd identity = new(0.0, 0.0, 0.0, 1.0);
        const double dt = 1.0 / 30.0;
        var noBeams = Array.Empty<DircmBeam>();
        IrSeekerState state = default;

        // 1. Far unresolved target must never initialize or overwrite the NCC template.
        var farPrim = new[] { MakePrimitive(new Vec3d(12000.0, 0.0, 5000.0), 1.0, 2500.0) };
        for (int t = 0; t < 10; t++)
        {
            EvalTick(spec, ref state, farPrim, noBeams, env, new Vec3d(0.0, 0.0, 5000.0), default, identity, t * dt, dt, out _, out IrSeekerDiagnostics farDiag);
            if (farDiag.FrameUpdated && !farDiag.ResolvedRegime)
            {
                Assert.False(state.Iir.TemplateValid);
            }
        }

        // 2. Acquire a clean resolved target so a template exists.
        var cleanPrim = new[] { MakePrimitive(new Vec3d(600.0, 0.0, 5000.0), 20.0, 1200.0) };
        for (int t = 10; t < 20; t++)
        {
            EvalTick(spec, ref state, cleanPrim, noBeams, env, new Vec3d(0.0, 0.0, 5000.0), default, identity, t * dt, dt, out _, out _);
        }

        Assert.True(state.Iir.TemplateValid);
        IirTemplate9x9 frozenTemplate = state.Iir.Template;

        // 3. A dimmer (< 25% flux) spectrally compatible nearby sub-blob must NOT freeze legitimate adaptation.
        var dimSubBlob = new[]
        {
            MakePrimitive(new Vec3d(595.0, 0.0, 5000.0), 20.0, 1200.0),
            MakePrimitive(new Vec3d(597.0, 3.0, 5000.0), 10.0, 120.0),
        };
        EvalTick(spec, ref state, dimSubBlob, noBeams, env, new Vec3d(0.0, 0.0, 5000.0), default, identity, 20 * dt, dt, out _, out IrSeekerDiagnostics dimDiag);
        Assert.True(dimDiag.Ncc > CpuIirRasterizer.TemplateAdaptMinNcc, $"Expected clean NCC > {CpuIirRasterizer.TemplateAdaptMinNcc}, got {dimDiag.Ncc:F3}.");
        IirTemplate9x9 adaptedTemplate = state.Iir.Template;
        Assert.NotEqual(frozenTemplate, adaptedTemplate);

        // 4. Inject a bright competing non-ringing flare blob right beside the target: template must stay frozen.
        var contested = new[]
        {
            MakePrimitive(new Vec3d(595.0, 0.0, 5000.0), 20.0, 1200.0),
            MakePrimitive(new Vec3d(597.0, 3.0, 5000.0), 10.0, 1400.0),
        };
        EvalTick(spec, ref state, contested, noBeams, env, new Vec3d(0.0, 0.0, 5000.0), default, identity, 21 * dt, dt, out _, out _);
        Assert.Equal(adaptedTemplate, state.Iir.Template);
    }
}
