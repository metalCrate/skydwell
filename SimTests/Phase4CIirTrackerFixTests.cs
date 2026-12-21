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

    private static double Distance(double au, double av, double bu, double bv) => Math.Sqrt(((au - bu) * (au - bu)) + ((av - bv) * (av - bv)));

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
        int lockedCount = 0;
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

                for (int slot = 0; slot < IirBlobTrackSlots.Length; slot++)
                {
                    IirBlobTrack track = seedState.Tracks[slot];
                    if (!track.Valid)
                    {
                        continue;
                    }

                    for (int b = 0; b < seedDiag.CclBlobCount; b++)
                    {
                        if (seedBlobs[b].IsRingingHalo)
                        {
                            double trackHaloDistance = Math.Sqrt(
                                ((track.U - seedBlobs[b].U) * (track.U - seedBlobs[b].U)) +
                                ((track.V - seedBlobs[b].V) * (track.V - seedBlobs[b].V)));
                            Assert.True(trackHaloDistance > 0.1, $"Point track store must not adopt ringing halo blob {b} (seed {seed}, frame {t}).");
                        }
                    }
                }
            }

            if (seedState.Phase == IrSeekerPhase.Locked)
            {
                lockedCount++;
                Assert.True(seedState.TrackFluxWm2 > 0.0, "Acquisition must select a positive core, never the negative ringing halo.");
                Assert.True(hasLastHalo);
                Assert.True(Math.Abs(seedState.LastCentroidU - lastHalo.U) > 1.5, $"Acquisition centroid {seedState.LastCentroidU:F2} must be on a bright core, not the merged halo center {lastHalo.U:F2}.");
            }
        }

        Assert.True(lockedCount > 0, "Halo-only locking check is vacuous: at least one nominal-noise seed must lock a bright core.");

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
    public void WarmCloudEdgeColdSideTroughIsRingingHaloNotColdTarget()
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

        // A huge warm opaque disk puts a near-vertical cold-sky/warm-cloud thermal step
        // through the frame. The high-pass cold-side trough touches the warm edge and its
        // raw annulus would otherwise include the warm plateau.
        const double radiusPx = 80.0;
        double radiusM = radiusPx * 3000.0 * spec.IfovRad;
        double area = Math.PI * radiusM * radiusM;
        Vec3d center = PixelOffsetPosition(3000.0, radiusPx, spec.IfovRad, sensor);
        var warmCloud = MakePrimitive(center, area, 2_000_000.0, opaque: true);
        Gen4IirState state = Gen4IirKernel.InitializeState(in spec, 7UL, 0);
        Gen4IirDiagnostics diag = default;
        for (int t = 0; t < 2; t++)
        {
            rasterizer.Rasterize(in spec, in state, new[] { warmCloud }, ReadOnlySpan<DircmBeam>.Empty, in env, sensor, default, identity, t * dt, dt, true, true, frame, out state, out diag);
        }

        CpuIirRasterizer.IirBlob[] blobs = ReadBlobs(rasterizer);
        CpuIirRasterizer.IirBlob warmEdge = default;
        CpuIirRasterizer.IirBlob coldTrough = default;
        bool sawWarmEdge = false;
        bool sawColdTrough = false;
        for (int b = 0; b < diag.CclBlobCount; b++)
        {
            CpuIirRasterizer.IirBlob blob = blobs[b];
            if (blob.Area > 0 && blob.Polarity > 0 && blob.Magnitude > 0.0f && !blob.IsRingingHalo)
            {
                warmEdge = blob;
                sawWarmEdge = true;
            }

            if (blob.Area > 0 && blob.Polarity < 0 && blob.DiameterPx > 8.0f)
            {
                coldTrough = blob;
                sawColdTrough = true;
            }
        }

        Assert.True(sawWarmEdge, "Warm cloud step fixture must produce a positive edge blob.");
        Assert.True(sawColdTrough, "Warm cloud step fixture must produce its negative cold-side trough.");
        Assert.True(coldTrough.IsRingingHalo, $"Cold-side trough of a warm-cloud step must be ringing, not a cold target (u={coldTrough.U:F2}, rawDiameter={coldTrough.RawDiameterPx:F2}).");
        Assert.True(Distance(warmEdge.U, warmEdge.V, coldTrough.U, coldTrough.V) < 8.0);
    }

    [Fact]
    public void StrongColdTargetCenteredInLargeHotPatchIsNotClassifiedAsRingingHalo()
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
        var hotPatch = MakePrimitive(new Vec3d(3000.0, 0.0, 5000.0), 4000.0, 400000.0, opaque: true);
        var coldTarget = MakePrimitive(new Vec3d(1500.0, 0.0, 5000.0), 60.0, 0.0, opaque: true);
        Gen4IirState state = Gen4IirKernel.InitializeState(in spec, 17UL, 0);
        Gen4IirDiagnostics diag = default;
        bool sawNonRingingCold = false;
        for (int t = 0; t < 12; t++)
        {
            rasterizer.Rasterize(in spec, in state, new[] { hotPatch, coldTarget }, ReadOnlySpan<DircmBeam>.Empty, in env, sensor, default, identity, t * dt, dt, true, true, frame, out state, out diag);
            if (t == 0)
            {
                CpuIirRasterizer.IirBlob[] firstBlobs = ReadBlobs(rasterizer);
                for (int b = 0; b < diag.CclBlobCount; b++)
                {
                    if (firstBlobs[b].Polarity < 0 && !firstBlobs[b].IsRingingHalo && firstBlobs[b].Magnitude > 0.0f)
                    {
                        sawNonRingingCold = true;
                    }
                }
            }
        }

        CpuIirRasterizer.IirBlob[] blobs = ReadBlobs(rasterizer);
        bool sawHardColdBlob = false;
        for (int b = 0; b < diag.CclBlobCount; b++)
        {
            if (blobs[b].Polarity < 0 && blobs[b].Magnitude > 0.0f &&
                Math.Abs(blobs[b].U - 31.5) < 2.0 && Math.Abs(blobs[b].V - 31.5) < 2.0 && blobs[b].Area < 100)
            {
                sawHardColdBlob = true;
                Assert.False(blobs[b].IsRingingHalo, $"Genuine cold target centered in a large hot patch must not be misclassified as ringing halo (area={blobs[b].Area}, u={blobs[b].U:F2}, v={blobs[b].V:F2}).");
            }
        }

        Assert.True(sawHardColdBlob, "Strong hot-background cold target must produce a negative blob.");
        Assert.True(sawNonRingingCold, "Strong hot-background cold target must remain non-ringing on the first rendered frame as well.");
    }

    [Fact]
    public void BrokenSingleSidedLobeAdjacentToBrightCoreIsRingingHalo()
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

        const double radiusPx = 80.0;
        double radiusM = radiusPx * 3000.0 * spec.IfovRad;
        double area = Math.PI * radiusM * radiusM;
        Vec3d warmCenter = PixelOffsetPosition(3000.0, radiusPx, spec.IfovRad, sensor);
        var warmCloud = MakePrimitive(warmCenter, area, 2_000_000.0, opaque: true);
        // Bright additive core sits 6 px into the cold side, breaking its ringing lobe
        // against the warm step (single-sided instead of a closed symmetric annulus).
        var brightCore = MakePrimitive(PixelOffsetPosition(1500.0, -6.0, spec.IfovRad, sensor), 1.0, 20000.0, opaque: false);
        Gen4IirState state = Gen4IirKernel.InitializeState(in spec, 7UL, 0);
        Gen4IirDiagnostics diag = default;
        for (int t = 0; t < 2; t++)
        {
            rasterizer.Rasterize(in spec, in state, new[] { warmCloud, brightCore }, ReadOnlySpan<DircmBeam>.Empty, in env, sensor, default, identity, t * dt, dt, true, true, frame, out state, out diag);
        }

        CpuIirRasterizer.IirBlob[] blobs = ReadBlobs(rasterizer);
        bool sawCore = false;
        bool sawBrokenLobe = false;
        for (int b = 0; b < diag.CclBlobCount; b++)
        {
            CpuIirRasterizer.IirBlob blob = blobs[b];
            if (blob.Area > 0 && blob.Polarity > 0 && blob.Magnitude > 0.001f && Math.Abs(blob.U - 25.5) < 2.0)
            {
                sawCore = true;
            }

            if (blob.Area > 100 && blob.Polarity < 0 && blob.IsRingingHalo && blob.U < 30.0 && Math.Abs(blob.U - 25.5) < 3.0)
            {
                sawBrokenLobe = true;
            }
        }

        Assert.True(sawCore, "Fixture must contain the bright core on the cold side.");
        Assert.True(sawBrokenLobe, "Broken single-sided lobe next to the bright core must be classified as ringing halo.");
    }

    [Fact]
    public void DualBandSpectralCompatibleUsesOneSidedPhysicalLowerBoundWithActiveReference()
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
        Assert.True(CpuIirRasterizer.SpectralCompatible(in dual, referenced, new CpuIirRasterizer.IirBlob { SpectralRatioValid = true, SpectralRatio = 3.01f }), "A moderate rise above the reference is a legitimate jet/plume change, not flare rejection.");
        Assert.True(CpuIirRasterizer.SpectralCompatible(in dual, referenced, new CpuIirRasterizer.IirBlob { SpectralRatioValid = true, SpectralRatio = 100.0f }), "There is no upper ratio bound for a hotter MWIR-dominant target component.");
        Assert.False(CpuIirRasterizer.SpectralCompatible(in dual, referenced, new CpuIirRasterizer.IirBlob { SpectralRatioValid = true, SpectralRatio = 1.32f }), "An abrupt downward move below the track-relative lower bound remains MTV-like.");

        // An IR-bright target uses the absolute hot-MTV floor even when its reference allows more downward drift.
        Gen4IirState brightReference = referenced with { SpectralReferenceRatio = 4.0 };
        Assert.False(CpuIirRasterizer.SpectralCompatible(in dual, brightReference, new CpuIirRasterizer.IirBlob { SpectralRatioValid = true, SpectralRatio = 1.49f }));
        Assert.True(CpuIirRasterizer.SpectralCompatible(in dual, brightReference, new CpuIirRasterizer.IirBlob { SpectralRatioValid = true, SpectralRatio = 1.5f }));
        Assert.True(CpuIirRasterizer.SpectralCompatible(in dual, brightReference, new CpuIirRasterizer.IirBlob { SpectralRatioValid = true, SpectralRatio = 8.0f }));

        // Dry-tail aircraft spectra overlap the low MTV band. Track those relatively instead of
        // misclassifying every low-ratio blob as a flare; a higher ratio is always accepted.
        Gen4IirState dryReference = referenced with { SpectralReferenceRatio = 0.264 };
        Assert.True(CpuIirRasterizer.SpectralCompatible(in dual, dryReference, new CpuIirRasterizer.IirBlob { SpectralRatioValid = true, SpectralRatio = 0.264f }));
        Assert.True(CpuIirRasterizer.SpectralCompatible(in dual, dryReference, new CpuIirRasterizer.IirBlob { SpectralRatioValid = true, SpectralRatio = 0.18f }));
        Assert.True(CpuIirRasterizer.SpectralCompatible(in dual, dryReference, new CpuIirRasterizer.IirBlob { SpectralRatioValid = true, SpectralRatio = 3.0f }));
        Assert.False(CpuIirRasterizer.SpectralCompatible(in dual, dryReference, new CpuIirRasterizer.IirBlob { SpectralRatioValid = true, SpectralRatio = 0.17f }));

        // A dry target briefly exposing a hot afterburning-plume ratio must not contaminate
        // the reference: the hotter accepted frame never updates it upward, so returning to
        // the normal dry ratio remains compatible. A cooler accepted ratio moves it down only.
        double dryBaseline = dryReference.SpectralReferenceRatio;
        Assert.Equal(dryBaseline, CpuIirRasterizer.AdaptSpectralReference(in dual, dryBaseline, 4.8), 12);
        Assert.True(CpuIirRasterizer.SpectralCompatible(in dual, dryReference, new CpuIirRasterizer.IirBlob { SpectralRatioValid = true, SpectralRatio = 0.264f }));
        double coolerReference = CpuIirRasterizer.AdaptSpectralReference(in dual, dryBaseline, 0.20);
        Assert.InRange(coolerReference, 0.2600, 0.2640);
        Assert.Equal(coolerReference, CpuIirRasterizer.AdaptSpectralReference(in dual, coolerReference, 4.8), 12);
        Assert.Equal(coolerReference, CpuIirRasterizer.AdaptSpectralReference(in dual, coolerReference, 0.10), 12);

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
        // Lower-reference (dry-like) baseline and a hot MWIR-dominant excursion. With the old
        // upward EMA a large excursion raises this low reference enough that the return frame
        // falls below the track-relative lower bound: the regression that lost lock here.
        RadiantPrimitive lowReferenceTarget = MakePrimitive(new Vec3d(range, 0.0, 5000.0), 1.0, 260.0, swir: 200.0, opaque: false);
        RadiantPrimitive redderComponent = MakePrimitive(new Vec3d(range, 0.0, 5000.0), 1.0, 400.0, swir: 20.0, opaque: false);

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
        Gen4IirDiagnostics baselineDiag = default;
        for (int t = 0; t < 6; t++)
        {
            trackingRasterizer.Rasterize(in spec, in trackingState, new[] { lowReferenceTarget }, ReadOnlySpan<DircmBeam>.Empty, in env, sensor, default, identity, t * dt, dt, true, true, frame, out trackingState, out baselineDiag);
        }

        Assert.Equal(IrSeekerPhase.Locked, trackingState.Phase);
        Assert.True(trackingState.HasSpectralReference);
        Assert.InRange(trackingState.SpectralReferenceRatio, 1.0, 1.8);
        double referenceBeforeExcursion = trackingState.SpectralReferenceRatio;
        double observedBaselineRatio = baselineDiag.SpectralRatio;

        // A hotter, MWIR-dominant target component may exceed the old reference*1.5 ceiling
        // as plume and nozzle separate. It is the same tracked object inside the kinematic gate,
        // so the spectral gate must not turn a legitimate ratio rise into three missed frames.
        double oldUpperBound = referenceBeforeExcursion * CpuIirRasterizer.TemplateAdaptMaxBrightnessRatio;
        uint breaksBeforeHigherRatio = trackingState.BreakLockCount;
        trackingRasterizer.Rasterize(in spec, in trackingState, new[] { redderComponent }, ReadOnlySpan<DircmBeam>.Empty, in env, sensor, default, identity, 6 * dt, dt, true, true, frame, out trackingState, out Gen4IirDiagnostics higherRatioDiag);
        Assert.Equal(IrSeekerPhase.Locked, trackingState.Phase);
        Assert.Equal(breaksBeforeHigherRatio, trackingState.BreakLockCount);
        Assert.Equal(0u, trackingState.BlobMissFrames);
        Assert.True(higherRatioDiag.SpectralRatio > oldUpperBound, $"Fixture must exercise the old upper rejection: observed={higherRatioDiag.SpectralRatio:F3}, old ceiling={oldUpperBound:F3}.");
        Assert.Equal(referenceBeforeExcursion, trackingState.SpectralReferenceRatio, 12);
        double oldUpwardEmaReference = referenceBeforeExcursion + (0.05 * (higherRatioDiag.SpectralRatio - referenceBeforeExcursion));
        Assert.True(observedBaselineRatio < oldUpwardEmaReference / CpuIirRasterizer.TemplateAdaptMaxBrightnessRatio, $"Fixture must exercise the ratchet: baseline={observedBaselineRatio:F3}, old EMA reference={oldUpwardEmaReference:F3}, old lower bound={oldUpwardEmaReference / 1.5:F3}.");

        // Returning to the established ratio after the hot excursion must keep the original
        // target locked. The old upward EMA would have made this baseline incompatible and
        // lost lock on the third consecutive return frame.
        for (int returned = 0; returned < 4; returned++)
        {
            trackingRasterizer.Rasterize(in spec, in trackingState, new[] { lowReferenceTarget }, ReadOnlySpan<DircmBeam>.Empty, in env, sensor, default, identity, (7 + returned) * dt, dt, true, true, frame, out trackingState, out _);
            Assert.Equal(IrSeekerPhase.Locked, trackingState.Phase);
            Assert.Equal(breaksBeforeHigherRatio, trackingState.BreakLockCount);
            Assert.Equal(0u, trackingState.BlobMissFrames);
        }

        for (int miss = 0; miss < 3; miss++)
        {
            trackingRasterizer.Rasterize(in spec, in trackingState, Array.Empty<RadiantPrimitive>(), ReadOnlySpan<DircmBeam>.Empty, in env, sensor, default, identity, (12 + miss) * dt, dt, true, true, frame, out trackingState, out _);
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

        // Nominal noise leaves the high-pass silhouette as a rim-only lobe for this large
        // uniform disk, which is exactly the fixture that exposes the old sqrt(2) overestimate.
        IrSeekerSpec diskSpec = IrSeekerSpec.Default(IrSeekerKind.Gen4Iir) with
        {
            IirCapabilityFlags = IirCapabilityFlags.LocalBackgroundFilter | IirCapabilityFlags.SilhouetteNcc,
        };
        const double diskRange = 1500.0;
        const double diskRadiusM = 12.62;
        double diskArea = Math.PI * diskRadiusM * diskRadiusM;
        double expectedDiskDiameterPx = 2.0 * Math.Atan2(diskRadiusM, diskRange) / diskSpec.IfovRad;
        var diskRasterizer = new CpuIirRasterizer();
        Gen4IirState diskState = Gen4IirKernel.InitializeState(in diskSpec, 3UL, 0);
        Gen4IirDiagnostics diskDiag = default;
        for (int t = 0; t < 2; t++)
        {
            var uniformDisk = MakePrimitive(new Vec3d(diskRange, 0.0, 5000.0), diskArea, 5000.0, opaque: true);
            diskRasterizer.Rasterize(in diskSpec, in diskState, new[] { uniformDisk }, ReadOnlySpan<DircmBeam>.Empty, in env, sensor, default, identity, t * dt, dt, true, true, frame, out diskState, out diskDiag);
        }

        CpuIirRasterizer.IirBlob[] diskBlobs = ReadBlobs(diskRasterizer);
        bool sawResolvedDisk = false;
        for (int b = 0; b < diskDiag.CclBlobCount; b++)
        {
            CpuIirRasterizer.IirBlob blob = diskBlobs[b];
            if (blob.Polarity > 0 && blob.DiameterPx >= CpuIirRasterizer.ResolvedDiameterPx && blob.Area > 80)
            {
                sawResolvedDisk = true;
                double legacyRimMomentDiameter = 2.0 * Math.Sqrt(2.0 * blob.RawMomentR2);
                Assert.True(
                    blob.RawDiameterPx < legacyRimMomentDiameter * 0.97,
                    $"Uniform disk fixture must distinguish the corrected silhouette diameter from the old rim-moment 2*sqrt(2*R2) estimate; new={blob.RawDiameterPx:F2}, old={legacyRimMomentDiameter:F2}.");
                Assert.True(
                    Math.Abs(blob.RawDiameterPx - expectedDiskDiameterPx) <= expectedDiskDiameterPx * 0.08,
                    $"Uniform resolved disk raw silhouette diameter must be near projected D={expectedDiskDiameterPx:F2} px, not rim-moment overestimate; raw={blob.RawDiameterPx:F2}, bbox={blob.BboxW}x{blob.BboxH}, highpassDiameter={blob.DiameterPx:F2}.");
            }
        }

        Assert.True(sawResolvedDisk, "Uniform opaque disk fixture must yield a resolved positive blob.");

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
        Assert.Equal(IrSeekerPhase.Locked, state.Phase);
        Assert.True(state.TemplateValid);
        Assert.True(state.LastNcc >= spec.NccBreakThreshold, $"Closing resolved target must remain locked with NCC above break threshold; ncc={state.LastNcc:F3}.");
    }

    [Fact]
    public void CoastReacquisitionGateGrowsSmoothlyAndSkipsLowNccDecoyForTargetInWidenedGate()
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
        double gateAt50Ms = CpuIirRasterizer.CoastReacquisitionGateRadiusPx(in defaultSpec, wasCoasting: true, coastElapsedS: 0.05);
        double gateAt100Ms = CpuIirRasterizer.CoastReacquisitionGateRadiusPx(in defaultSpec, wasCoasting: true, coastElapsedS: 0.10);
        double gateAt200Ms = CpuIirRasterizer.CoastReacquisitionGateRadiusPx(in defaultSpec, wasCoasting: true, coastElapsedS: 0.20);
        Assert.True(gateAt50Ms > CpuIirRasterizer.KinematicGatePx && gateAt50Ms < gateAt100Ms && gateAt100Ms < gateAt200Ms);
        Assert.True(gateAt100Ms < CpuIirRasterizer.KinematicGatePx + 6.0, $"Coast gate must grow smoothly rather than snapping to the angular cap on frame 2; gate(0.10)={gateAt100Ms:F3}.");
        double expectedGateAt100Ms = CpuIirRasterizer.KinematicGatePx +
            (0.5 * CpuIirRasterizer.CoastReacquisitionAngularAccelerationRadps2 * 0.10 * 0.10 / defaultSpec.IfovRad);
        Assert.Equal(expectedGateAt100Ms, gateAt100Ms, 6);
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

        Assert.True(
            CpuIirRasterizer.CoastReacquisitionGateRadiusPx(in spec, wasCoasting: true, coastElapsedS: 0.10 + dt) > 6.0,
            "Coast reacquisition frame must reach the 6 px maneuvering target in the widened gate.");

        // Target has maneuvered 6 px away from the stale inertial prediction (outside the
        // rigid 4 px gate). A resolved, polarity- and spectrally-compatible oversized disk
        // decoy sits inside the rigid 4 px gate but has low NCC against the target template.
        Vec3d targetPosition = PixelOffsetPosition(range, 6.0, spec.IfovRad, sensor);
        Vec3d decoyPosition = PixelOffsetPosition(range, -2.5, spec.IfovRad, sensor);
        var maneuveringTarget = MakePrimitive(targetPosition, 20.0, 1000.0, swir: 500.0);
        var lowNccResolvedDecoy = MakePrimitive(decoyPosition, 230.0, 1000.0, swir: 500.0, opaque: true);

        Gen4IirState decoyState = state;
        bool decoyRendered = rasterizer.Rasterize(in spec, in decoyState, new[] { lowNccResolvedDecoy }, ReadOnlySpan<DircmBeam>.Empty, in env, sensor, default, identity, 10 * dt, dt, true, true, frame, out decoyState, out Gen4IirDiagnostics decoyDiag);
        Assert.True(decoyRendered);
        CpuIirRasterizer.IirBlob[] decoyBlobs = ReadBlobs(rasterizer);
        CpuIirRasterizer.IirBlob decoyBlob = default;
        bool sawDecoy = false;
        for (int b = 0; b < decoyDiag.CclBlobCount; b++)
        {
            CpuIirRasterizer.IirBlob blob = decoyBlobs[b];
            if (blob.Area > 0 && blob.Polarity > 0 && blob.DiameterPx >= CpuIirRasterizer.ResolvedDiameterPx && Distance(blob.U, blob.V, 31.5, 31.5) <= CpuIirRasterizer.KinematicGatePx)
            {
                decoyBlob = blob;
                sawDecoy = true;
                break;
            }
        }

        Assert.True(sawDecoy, "Decoy must be a resolved positive blob inside the rigid 4 px coast gate.");
        Assert.True(CpuIirRasterizer.SpectralCompatible(in spec, decoyState, decoyBlob), "Decoy must be spectrally compatible with the target reference.");
        Assert.Equal(IrSeekerPhase.Coasting, decoyState.Phase);

        Gen4IirState bothState = state;
        bool rendered = rasterizer.Rasterize(in spec, in bothState, new[] { maneuveringTarget, lowNccResolvedDecoy }, ReadOnlySpan<DircmBeam>.Empty, in env, sensor, default, identity, 10 * dt, dt, true, true, frame, out Gen4IirState reacquired, out Gen4IirDiagnostics diag);

        Assert.True(rendered);
        Assert.Equal(IrSeekerPhase.Locked, reacquired.Phase);
        Assert.True(diag.Tone);
        Assert.True(reacquired.TemplateValid);
        Assert.True(reacquired.LastNcc >= spec.NccBreakThreshold, $"True target must pass NccBreakThreshold in widened pass; ncc={reacquired.LastNcc:F3}.");
        Assert.True(diag.TargetCentroidU > 34.0, $"Coast reacquisition should recover the maneuvering target at u~37.5, not the low-NCC decoy inside the rigid gate; u={diag.TargetCentroidU:F2} v={diag.TargetCentroidV:F2}.");
        Assert.InRange(diag.TargetCentroidU, 36.0, 39.0);
        Assert.InRange(diag.TargetCentroidV, 30.5, 32.5);
        Assert.Equal(0u, reacquired.BreakLockCount);
        CpuIirRasterizer.IirBlob[] bothBlobs = ReadBlobs(rasterizer);
        bool decoyStillInsideRigidGate = false;
        for (int b = 0; b < diag.CclBlobCount; b++)
        {
            CpuIirRasterizer.IirBlob blob = bothBlobs[b];
            if (blob.Area > 0 && blob.Polarity > 0 && blob.U < 31.0 && blob.DiameterPx >= CpuIirRasterizer.ResolvedDiameterPx && Distance(blob.U, blob.V, 31.5, 31.5) <= CpuIirRasterizer.KinematicGatePx)
            {
                decoyStillInsideRigidGate = true;
            }
        }

        Assert.True(decoyStillInsideRigidGate, "With both objects present, the low-NCC decoy blob must remain inside the rigid 4 px gate during the widened-pass test.");
    }
}
