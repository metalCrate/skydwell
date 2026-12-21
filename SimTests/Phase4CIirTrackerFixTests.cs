using System;
using System.Reflection;
using SimCore;
using SimCore.Contracts;
using Xunit;

namespace SimTests;

/// <summary>
/// Phase 4C blind IIR tracker fixes: high-pass ringing polarity, invalid dual-band ratios,
/// raw-frame NCC sampling scale, and coast reacquisition gating.
/// </summary>
public sealed class Phase4CIirTrackerFixTests
{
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

    private static CpuIirRasterizer.IirBlob[] ReadBlobs(CpuIirRasterizer rasterizer)
    {
        FieldInfo field = typeof(CpuIirRasterizer).GetField("_blobs", BindingFlags.Instance | BindingFlags.NonPublic)!;
        return (CpuIirRasterizer.IirBlob[])field.GetValue(rasterizer)!;
    }

    private static Vec3d PixelOffsetPosition(double rangeM, double offsetPx, double ifovRad, Vec3d sensorPosition)
    {
        double angle = offsetPx * ifovRad;
        return new Vec3d(
            sensorPosition.X + (rangeM * Math.Cos(angle)),
            sensorPosition.Y + (rangeM * Math.Sin(angle)),
            sensorPosition.Z);
    }

    [Fact]
    public void LocalBackgroundHighPassNegativeHaloIsNeverAcquiredAndColdTargetRemainsTrackable()
    {
        IrSeekerSpec spec = IrSeekerSpec.Default(IrSeekerKind.Gen4Iir) with
        {
            IirCapabilityFlags = IirCapabilityFlags.LocalBackgroundFilter,
        };
        OpticalEnvironment env = NightEnvironment();
        Vec3d sensor = new(0.0, 0.0, 5000.0);
        Quatd identity = new(0.0, 0.0, 0.0, 1.0);
        const double dt = 1.0 / 30.0;
        var rasterizer = new CpuIirRasterizer();
        var frame = new float[CpuIirRasterizer.PixelCount];

        // Two bright unresolved cores 6 px apart produce two positive blobs whose
        // merged negative high-pass halo has larger sumAbs magnitude than either core.
        double dy = 3.0 * 1500.0 * spec.IfovRad;
        var brightCoreA = MakePrimitive(new Vec3d(1500.0, dy, 5000.0), 1.0, 20000.0, opaque: false);
        var brightCoreB = MakePrimitive(new Vec3d(1500.0, -dy, 5000.0), 1.0, 20000.0, opaque: false);
        var brightCoreSet = new[] { brightCoreA, brightCoreB };
        for (int seed = 0; seed < 8; seed++)
        {
            Gen4IirState seedState = Gen4IirKernel.InitializeState(in spec, (ulong)seed, 0);
            CpuIirRasterizer.IirBlob lastHalo = default;
            bool hasLastHalo = false;
            for (int t = 0; t < 4; t++)
            {
                rasterizer.Rasterize(
                    in spec,
                    in seedState,
                    brightCoreSet,
                    ReadOnlySpan<DircmBeam>.Empty,
                    in env,
                    sensor,
                    default,
                    identity,
                    t * dt,
                    dt,
                    true,
                    true,
                    frame,
                    out seedState,
                    out Gen4IirDiagnostics seedDiag);

                CpuIirRasterizer.IirBlob[] seedBlobs = ReadBlobs(rasterizer);
                bool seedHalo = false;
                for (int b = 0; b < seedDiag.CclBlobCount; b++)
                {
                    if (seedBlobs[b].Polarity < 0 && seedBlobs[b].IsRingingHalo)
                    {
                        seedHalo = true;
                        lastHalo = seedBlobs[b];
                        hasLastHalo = true;
                        break;
                    }
                }

                Assert.True(seedHalo, $"Noisy negative halo must be classified as ringing (seed {seed}, frame {t}).");
            }

            if (seedState.Phase == IrSeekerPhase.Locked)
            {
                Assert.True(seedState.TrackFluxWm2 > 0.0, "Acquisition must select a positive core, never the negative ringing halo.");
                Assert.True(hasLastHalo);
                Assert.True(Math.Abs(seedState.LastCentroidU - lastHalo.U) > 1.5, $"Acquisition centroid {seedState.LastCentroidU:F2} must be on a bright core, not the merged halo center {lastHalo.U:F2}.");
            }
        }

        // The merged halo still has larger sumAbs than either positive core under the
        // nominal-noise fixture, so magnitude-only selection would prefer it without c1.
        Gen4IirState magnitudeState = Gen4IirKernel.InitializeState(in spec, 0UL, 0);
        rasterizer.Rasterize(
            in spec,
            in magnitudeState,
            brightCoreSet,
            ReadOnlySpan<DircmBeam>.Empty,
            in env,
            sensor,
            default,
            identity,
            0.0,
            dt,
            true,
            true,
            frame,
            out _,
            out Gen4IirDiagnostics magnitudeDiag);
        CpuIirRasterizer.IirBlob[] magnitudeBlobs = ReadBlobs(rasterizer);
        int haloIndex = -1;
        double strongestPositiveCore = 0.0;
        for (int b = 0; b < magnitudeDiag.CclBlobCount; b++)
        {
            CpuIirRasterizer.IirBlob blob = magnitudeBlobs[b];
            if (blob.Polarity > 0 && blob.Magnitude > strongestPositiveCore)
            {
                strongestPositiveCore = blob.Magnitude;
            }

            if (blob.IsRingingHalo)
            {
                haloIndex = b;
            }
        }

        Assert.True(haloIndex >= 0, "LocalBackgroundFilter should label the negative halo around the bright cores as ringing.");
        Assert.True(magnitudeBlobs[haloIndex].Polarity < 0);
        Assert.True(magnitudeBlobs[haloIndex].Magnitude > strongestPositiveCore, "Fixture must make the negative halo larger in sumAbs than any positive core.");

        // A genuine cold target (opaque zero-intensity solid) on a localized hot opaque patch
        // keeps negative raw contrast against its local annulus even though the patch is
        // smaller than half the frame and does not dominate the global raw median.
        var hotPatch = MakePrimitive(new Vec3d(3000.0, 0.0, 5000.0), 4000.0, 4000.0, opaque: true);
        var coldTarget = MakePrimitive(new Vec3d(1500.0, 0.0, 5000.0), 60.0, 0.0, opaque: true);
        Gen4IirState coldState = Gen4IirKernel.InitializeState(in spec, 17UL, 0);
        Gen4IirDiagnostics coldDiag = default;
        for (int t = 0; t < 12; t++)
        {
            rasterizer.Rasterize(
                in spec,
                in coldState,
                new[] { hotPatch, coldTarget },
                ReadOnlySpan<DircmBeam>.Empty,
                in env,
                sensor,
                default,
                identity,
                t * dt,
                dt,
                true,
                true,
                frame,
                out coldState,
                out coldDiag);
        }

        CpuIirRasterizer.IirBlob[] coldBlobs = ReadBlobs(rasterizer);
        bool sawGenuineNegative = false;
        for (int b = 0; b < coldDiag.CclBlobCount; b++)
        {
            CpuIirRasterizer.IirBlob blob = coldBlobs[b];
            if (blob.Polarity < 0 && !blob.IsRingingHalo && blob.Magnitude > 0.0f)
            {
                sawGenuineNegative = true;
            }
        }

        Assert.True(sawGenuineNegative, "Cold target on a localized hot background must remain a non-ringing negative blob.");
        Assert.Equal(IrSeekerPhase.Locked, coldState.Phase);
        Assert.True(coldDiag.Tone);
        Assert.True(coldState.TrackFluxWm2 < 0.0, $"Cold target should acquire with negative polarity, flux={coldState.TrackFluxWm2:E3}.");
    }

    [Fact]
    public void DualBandSpectralCompatibleRejectsInvalidOrNonPositiveRatiosWithActiveReference()
    {
        IrSeekerSpec dual = IrSeekerSpec.Default(IrSeekerKind.Gen4Iir) with
        {
            IirCapabilityFlags = IrSeekerSpec.Default(IrSeekerKind.Gen4Iir).IirCapabilityFlags | IirCapabilityFlags.DualBandSpectralGate,
        };
        Gen4IirState referenced = default(Gen4IirState) with { HasSpectralReference = true, SpectralReferenceRatio = 2.0 };

        Assert.False(CpuIirRasterizer.SpectralCompatible(in dual, referenced, new CpuIirRasterizer.IirBlob { SpectralRatioValid = false, SpectralRatio = 0.0f }));
        Assert.False(CpuIirRasterizer.SpectralCompatible(in dual, referenced, new CpuIirRasterizer.IirBlob { SpectralRatioValid = false, SpectralRatio = 2.0f }));
        Assert.False(CpuIirRasterizer.SpectralCompatible(in dual, referenced, new CpuIirRasterizer.IirBlob { SpectralRatioValid = true, SpectralRatio = 0.0f }));
        Assert.False(CpuIirRasterizer.SpectralCompatible(in dual, referenced, new CpuIirRasterizer.IirBlob { SpectralRatioValid = true, SpectralRatio = -2.0f }));
        Assert.False(CpuIirRasterizer.SpectralCompatible(in dual, referenced, new CpuIirRasterizer.IirBlob { SpectralRatioValid = true, SpectralRatio = float.NaN }));

        Assert.True(CpuIirRasterizer.SpectralCompatible(in dual, referenced, new CpuIirRasterizer.IirBlob { SpectralRatioValid = true, SpectralRatio = 2.0f }));
        Assert.True(CpuIirRasterizer.SpectralCompatible(in dual, referenced, new CpuIirRasterizer.IirBlob { SpectralRatioValid = true, SpectralRatio = 1.5f }));
        Assert.True(CpuIirRasterizer.SpectralCompatible(in dual, referenced, new CpuIirRasterizer.IirBlob { SpectralRatioValid = true, SpectralRatio = 2.99f }));
        Assert.False(CpuIirRasterizer.SpectralCompatible(in dual, referenced, new CpuIirRasterizer.IirBlob { SpectralRatioValid = true, SpectralRatio = 3.01f }));
        Assert.False(CpuIirRasterizer.SpectralCompatible(in dual, referenced, new CpuIirRasterizer.IirBlob { SpectralRatioValid = true, SpectralRatio = 1.32f }));

        Gen4IirState noReference = referenced with { HasSpectralReference = false };
        Assert.True(CpuIirRasterizer.SpectralCompatible(in dual, noReference, new CpuIirRasterizer.IirBlob { SpectralRatioValid = false, SpectralRatio = 0.0f }));
        Gen4IirState zeroReference = referenced with { SpectralReferenceRatio = 0.0 };
        Assert.True(CpuIirRasterizer.SpectralCompatible(in dual, zeroReference, new CpuIirRasterizer.IirBlob { SpectralRatioValid = false, SpectralRatio = 0.0f }));

        IrSeekerSpec noDual = dual with { IirCapabilityFlags = dual.IirCapabilityFlags & ~IirCapabilityFlags.DualBandSpectralGate };
        Assert.True(CpuIirRasterizer.SpectralCompatible(in noDual, referenced, new CpuIirRasterizer.IirBlob { SpectralRatioValid = false, SpectralRatio = 0.0f }));
    }

    [Fact]
    public void DualBandSearchingAcquisitionRespectsActiveSpectralReferenceAndBreakClearsIt()
    {
        IrSeekerSpec spec = IrSeekerSpec.Default(IrSeekerKind.Gen4Iir) with
        {
            IirCapabilityFlags = IirCapabilityFlags.LocalBackgroundFilter | IirCapabilityFlags.DualBandSpectralGate | IirCapabilityFlags.AgcIntegrationControl,
            NoiseEquivalentIrradianceWm2 = 1e-9,
            MwirBlipNoiseCoefficientWm2 = 0.0,
            SwirBlipNoiseCoefficientWm2 = 0.0,
        };
        OpticalEnvironment env = NightEnvironment();
        Vec3d sensor = new(0.0, 0.0, 5000.0);
        Quatd identity = new(0.0, 0.0, 0.0, 1.0);
        const double dt = 1.0 / 30.0;
        const double range = 5000.0;
        RadiantPrimitive compatibleTarget = MakePrimitive(new Vec3d(range, 0.0, 5000.0), 1.0, 400.0, swir: 200.0, opaque: false);
        RadiantPrimitive incompatibleFlare = MakePrimitive(new Vec3d(range, 0.0, 5000.0), 1.0, 700.0, swir: 15000.0, opaque: false);

        var rasterizer = new CpuIirRasterizer();
        var frame = new float[CpuIirRasterizer.PixelCount];
        Gen4IirState searching = default;
        rasterizer.Rasterize(in spec, in searching, Array.Empty<RadiantPrimitive>(), ReadOnlySpan<DircmBeam>.Empty, in env, sensor, default, identity, 0.0, dt, true, true, frame, out searching, out _);
        searching = searching with { HasSpectralReference = true, SpectralReferenceRatio = 2.0 };

        rasterizer.Rasterize(in spec, in searching, new[] { incompatibleFlare }, ReadOnlySpan<DircmBeam>.Empty, in env, sensor, default, identity, dt, dt, true, true, frame, out Gen4IirState rejected, out Gen4IirDiagnostics rejectedDiag);
        Assert.Equal(IrSeekerPhase.Searching, rejected.Phase);
        Assert.False(rejected.TentativeValid, "SWIR-heavy flare must not pass acquisition while an active target reference exists.");
        Assert.Equal(0u, rejected.TentativeHits);
        Assert.True(rejectedDiag.CclBlobCount >= 1, "The incompatible flare must be present as a labeled blob that the spectral gate rejects.");

        rasterizer.Rasterize(in spec, in searching, new[] { compatibleTarget }, ReadOnlySpan<DircmBeam>.Empty, in env, sensor, default, identity, dt, dt, true, true, frame, out Gen4IirState accepted, out Gen4IirDiagnostics acceptedDiag);
        Assert.Equal(IrSeekerPhase.Searching, accepted.Phase);
        Assert.True(accepted.TentativeValid, "Compatible target should pass acquisition with the active reference.");
        Assert.Equal(1u, accepted.TentativeHits);
        Assert.True(acceptedDiag.CclBlobCount >= 1);

        // Once the target is locked, remove it long enough to break lock; ResetTrackState
        // must clear the spectral reference so a fresh search is not stuck on the old ratio.
        Gen4IirState trackingState = default;
        var trackingRasterizer = new CpuIirRasterizer();
        for (int t = 0; t < 6; t++)
        {
            trackingRasterizer.Rasterize(in spec, in trackingState, new[] { compatibleTarget }, ReadOnlySpan<DircmBeam>.Empty, in env, sensor, default, identity, t * dt, dt, true, true, frame, out trackingState, out _);
        }

        Assert.Equal(IrSeekerPhase.Locked, trackingState.Phase);
        Assert.True(trackingState.HasSpectralReference);
        Assert.InRange(trackingState.SpectralReferenceRatio, 1.5, 2.5);

        for (int miss = 0; miss < 3; miss++)
        {
            trackingRasterizer.Rasterize(in spec, in trackingState, Array.Empty<RadiantPrimitive>(), ReadOnlySpan<DircmBeam>.Empty, in env, sensor, default, identity, (6 + miss) * dt, dt, true, true, frame, out trackingState, out _);
        }

        Assert.Equal(IrSeekerPhase.Lost, trackingState.Phase);
        Assert.True(trackingState.BreakLockCount >= 1u);
        Assert.False(trackingState.HasSpectralReference, "BreakLock/ResetTrackState must clear the active spectral reference.");
        Assert.Equal(0.0, trackingState.SpectralReferenceRatio);
    }

    [Fact]
    public void NccSamplingScaleUsesRawSilhouetteExtentUnderLocalBackground()
    {
        var collapsed = new CpuIirRasterizer.IirBlob { DiameterPx = 4.2f, RawDiameterPx = 8.0f };
        Assert.Equal(1.0, CpuIirRasterizer.NccSamplingStepPx(in collapsed, localFilter: false));
        Assert.Equal(1.0, CpuIirRasterizer.NccSamplingStepPx(in collapsed, localFilter: true));

        var grown = new CpuIirRasterizer.IirBlob { DiameterPx = 4.2f, RawDiameterPx = 24.0f };
        Assert.Equal(3.0, CpuIirRasterizer.NccSamplingStepPx(in grown, localFilter: true));
        Assert.Equal(1.0, CpuIirRasterizer.NccSamplingStepPx(in grown, localFilter: false));

        var legacy = new CpuIirRasterizer.IirBlob { DiameterPx = 24.0f, RawDiameterPx = 4.2f };
        Assert.Equal(3.0, CpuIirRasterizer.NccSamplingStepPx(in legacy, localFilter: false));
        Assert.Equal(3.0, CpuIirRasterizer.NccSamplingStepPx(in legacy, localFilter: true));

        IrSeekerSpec spec = IrSeekerSpec.Default(IrSeekerKind.Gen4Iir) with
        {
            IirCapabilityFlags = IirCapabilityFlags.LocalBackgroundFilter | IirCapabilityFlags.SilhouetteNcc,
            NoiseEquivalentIrradianceWm2 = 1e-9,
            MwirBlipNoiseCoefficientWm2 = 0.0,
            SwirBlipNoiseCoefficientWm2 = 0.0,
        };
        OpticalEnvironment env = NightEnvironment();
        Vec3d sensor = new(0.0, 0.0, 5000.0);
        Quatd identity = new(0.0, 0.0, 0.0, 1.0);
        const double dt = 1.0 / 30.0;
        var rasterizer = new CpuIirRasterizer();
        var frame = new float[CpuIirRasterizer.PixelCount];
        Gen4IirState state = default;
        double minStep = double.MaxValue;
        double maxStep = 0.0;
        int samples = 0;
        for (int t = 0; t < 130; t++)
        {
            double time = t * dt;
            double range = Math.Max(320.0, 3000.0 - (650.0 * time));
            var target = MakePrimitive(new Vec3d(range, 0.0, 5000.0), 20.0, 1000.0);
            bool rendered = rasterizer.Rasterize(in spec, in state, new[] { target }, ReadOnlySpan<DircmBeam>.Empty, in env, sensor, default, identity, time, dt, true, true, frame, out state, out _);
            if (rendered && state.TemplateValid && state.ResolvedRegime)
            {
                double step = rasterizer.LastNccStepPx;
                minStep = Math.Min(minStep, step);
                maxStep = Math.Max(maxStep, step);
                samples++;
            }
        }

        Assert.True(samples >= 20, $"Expected resolved NCC samples while closing, samples={samples}.");
        Assert.True(minStep >= 1.0);
        Assert.True(maxStep > minStep * 1.5 && maxStep > 1.5, $"NCC sampling step should grow with raw silhouette extent under LocalBg, min={minStep:F2} max={maxStep:F2}.");
    }

    [Fact]
    public void CoastReacquisitionWidensGateAndRejectsNearbyPointFlareForManeuveringTarget()
    {
        IrSeekerSpec spec = IrSeekerSpec.Default(IrSeekerKind.Gen4Iir) with
        {
            IirCapabilityFlags = IirCapabilityFlags.LocalBackgroundFilter | IirCapabilityFlags.AgcIntegrationControl | IirCapabilityFlags.SilhouetteNcc | IirCapabilityFlags.InsTerminalCoast | IirCapabilityFlags.DualBandSpectralGate,
            NoiseEquivalentIrradianceWm2 = 1e-9,
            MwirBlipNoiseCoefficientWm2 = 0.0,
            SwirBlipNoiseCoefficientWm2 = 0.0,
        };
        IrSeekerSpec defaultSpec = IrSeekerSpec.Default(IrSeekerKind.Gen4Iir);
        Assert.Equal(CpuIirRasterizer.KinematicGatePx, CpuIirRasterizer.CoastReacquisitionGateRadiusPx(in defaultSpec, wasCoasting: false, coastElapsedS: 1.0), 6);
        Assert.Equal(CpuIirRasterizer.KinematicGatePx + 6.0, CpuIirRasterizer.CoastReacquisitionGateRadiusPx(in defaultSpec, wasCoasting: true, coastElapsedS: 1.0), 6);
        OpticalEnvironment env = NightEnvironment();
        Vec3d sensor = new(0.0, 0.0, 5000.0);
        Quatd identity = new(0.0, 0.0, 0.0, 1.0);
        const double dt = 1.0 / 30.0;
        const double range = 1500.0;
        var rasterizer = new CpuIirRasterizer();
        var frame = new float[CpuIirRasterizer.PixelCount];
        Gen4IirState state = default;
        for (int t = 0; t < 10; t++)
        {
            var target = MakePrimitive(new Vec3d(range, 0.0, 5000.0), 20.0, 1000.0, swir: 500.0);
            rasterizer.Rasterize(in spec, in state, new[] { target }, ReadOnlySpan<DircmBeam>.Empty, in env, sensor, default, identity, t * dt, dt, true, true, frame, out state, out _);
        }

        Assert.Equal(IrSeekerPhase.Locked, state.Phase);
        Assert.True(state.TemplateValid && state.ResolvedRegime);
        Assert.True(state.HasSpectralReference);
        Vec3d centerLos = state.LosDirWorld;
        state = state with
        {
            Phase = IrSeekerPhase.Coasting,
            InertialCoastActive = true,
            CoastByNcc = true,
            CoastBySaturation = false,
            CoastElapsedS = 0.10,
            CoastStartTimeS = 0.0,
            CoastClearFrames = 0,
            BlobMissFrames = 0,
            CoastTriggerCount = 1,
            LosDirWorld = centerLos,
            LosRateWorldRadps = default,
            TrackCentroidDirBody = centerLos,
            LastCentroidErrorRd = default,
            GimbalSlavingActive = true,
        };

        // Target has maneuvered 6 px away from the stale inertial prediction (outside the
        // rigid 4 px gate), while a SWIR-weak/point-like flare sits 2 px from prediction.
        Vec3d targetPosition = PixelOffsetPosition(range, 6.0, spec.IfovRad, sensor);
        Vec3d flarePosition = PixelOffsetPosition(range, -2.0, spec.IfovRad, sensor);
        var maneuveringTarget = MakePrimitive(targetPosition, 20.0, 1000.0, swir: 500.0);
        var nearbyFlare = MakePrimitive(flarePosition, 0.25, 50.0, swir: 25000.0, opaque: false);
        bool rendered = rasterizer.Rasterize(in spec, in state, new[] { maneuveringTarget, nearbyFlare }, ReadOnlySpan<DircmBeam>.Empty, in env, sensor, default, identity, 10 * dt, dt, true, true, frame, out Gen4IirState reacquired, out Gen4IirDiagnostics diag);

        Assert.True(rendered);
        Assert.Equal(IrSeekerPhase.Locked, reacquired.Phase);
        Assert.True(diag.Tone);
        Assert.True(reacquired.TemplateValid);
        Assert.True(diag.TargetCentroidU > 34.0, $"Coast reacquisition should recover the maneuvering target at u~37.5, not the nearby flare at u~29.5; u={diag.TargetCentroidU:F2} v={diag.TargetCentroidV:F2}.");
        Assert.InRange(diag.TargetCentroidU, 36.0, 39.0);
        Assert.InRange(diag.TargetCentroidV, 30.5, 32.5);
        Assert.Equal(0u, reacquired.BreakLockCount);
    }
}
