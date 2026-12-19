using System;
using SimCore;
using SimCore.Contracts;
using Xunit;

namespace SimTests;

/// <summary>
/// Capacity-sweep and large-outcome coverage for the tracker kernel. Exercises
/// <see cref="TrackerAndFusion.Step"/> directly with 1/4/16/100/256 track slots, outcome spans
/// beyond the legacy 256-entry validation cap (including the 2048-entry detection/outcome scratch
/// bound that <c>SimWorld.MaxRfDetectionsPerStep</c> reports for a 512-entity world), full
/// 256-slot occupancy/recycling, and warmed zero-allocation/zero-Gen0 behaviour.
/// </summary>
public sealed class TrackerKernelCapacityTests
{
    private const double SensorCenterFreqHz = 10.0e9;

    private static TrackerConfig MakeConfig(int maxTracks, byte initM = 3, byte initN = 4) => new()
    {
        InitM = initM,
        InitN = initN,
        CoastThresholdS = 0.25,
        DropThresholdS = 1.0,
        GateGamma = 25.0,
        DefaultAngleRangeM = 15_000.0,
        AccelDecayTauS = 2.0,
        MaxTracks = maxTracks,
        Imm = new ImmModelParams
        {
            CvProcessNoiseM2ps3 = 0.2,
            CaProcessNoiseM2ps5 = 50.0,
            TransitionCvToCv = 0.92,
            TransitionCaToCa = 0.92,
            InitialVelSigmaMps = 50.0,
            InitialAccelSigmaMps2 = 10.0,
        },
    };

    private static CcmOutcome MakeAccepted3D(Vec3d posM, Vec3d velMps, EntityHandle target, double rangeSigmaM = 5.0, double angleSigmaRad = 0.002)
    {
        double r = Math.Sqrt((posM.X * posM.X) + (posM.Y * posM.Y) + (posM.Z * posM.Z));
        double az = Math.Atan2(posM.Y, posM.X);
        double el = Math.Atan2(posM.Z, Math.Sqrt((posM.X * posM.X) + (posM.Y * posM.Y)));
        double vr = ((velMps.X * posM.X) + (velMps.Y * posM.Y) + (velMps.Z * posM.Z)) / Math.Max(1.0, r);
        double lambda = RfMath.SpeedOfLightMps / SensorCenterFreqHz;
        return new CcmOutcome
        {
            Accepted = true,
            Detection = new RfDetection
            {
                Source = EntityHandle.Create(1, 1),
                Target = target,
                Kind = RfMeasurementKind.Full3D,
                Mask = MeasurementMask.Range | MeasurementMask.Azimuth | MeasurementMask.Elevation | MeasurementMask.Doppler,
                Band = RfBand.X,
                CenterFrequencyHz = SensorCenterFreqHz,
                RangeM = r,
                AzRad = az,
                ElRad = el,
                DopplerHz = (-2.0 * vr) / lambda,
                RangeSigmaM = rangeSigmaM,
                AngleSigmaRad = angleSigmaRad,
                DopplerSigmaHz = 100.0,
                SinrLin = 20.0,
                SnrLin = 20.0,
            },
        };
    }

    private static Vec3d TargetPosition(int index, double timeS) => index switch
    {
        0 => new Vec3d(10_000.0 - (250.0 * timeS), 0.0, 5_000.0),
        1 => new Vec3d(11_000.0 - (180.0 * timeS), 2_500.0 + (30.0 * timeS), 5_200.0),
        _ => new Vec3d(12_000.0 - (220.0 * timeS), -3_000.0 - (20.0 * timeS), 4_800.0 + (10.0 * timeS)),
    };

    private static Vec3d TargetVelocity(int index) => index switch
    {
        0 => new Vec3d(-250.0, 0.0, 0.0),
        1 => new Vec3d(-180.0, 30.0, 0.0),
        _ => new Vec3d(-220.0, -20.0, 10.0),
    };

    private static EntityHandle TargetHint(int index) => EntityHandle.Create((uint)(101 + index), 1);

    private static CcmOutcome TargetOutcome(int index, double timeS) =>
        MakeAccepted3D(TargetPosition(index, timeS), TargetVelocity(index), TargetHint(index));

    private static double Distance(Vec3d a, Vec3d b)
    {
        double dx = a.X - b.X;
        double dy = a.Y - b.Y;
        double dz = a.Z - b.Z;
        return Math.Sqrt((dx * dx) + (dy * dy) + (dz * dz));
    }

    private static int CountActive(TrackSlot[] tracks)
    {
        int active = 0;
        for (int i = 0; i < tracks.Length; i++)
        {
            if (tracks[i].State != TrackLifecycleState.Dropped)
            {
                active++;
            }
        }

        return active;
    }

    /// <summary>Accepted outcome with no measurement mask: valid input, gates at +infinity, never initiates.</summary>
    private static CcmOutcome MakeAngleLessOutcome() => new()
    {
        Accepted = true,
        Detection = new RfDetection
        {
            Kind = RfMeasurementKind.Full3D,
            Mask = MeasurementMask.None,
            Band = RfBand.X,
            CenterFrequencyHz = SensorCenterFreqHz,
            AngleSigmaRad = 0.002,
        },
    };

    private static Vec3d FarClutterPosition(int ordinal) => new(
        35_000.0 + ((ordinal * 37) % 5_000),
        -25_000.0 + ((ordinal * 53) % 4_000),
        9_000.0 + ((ordinal * 17) % 1_000));

    /// <summary>
    /// Large-outcome frame. Real (gating) detections sit at indices 0..2 on the first dwell so
    /// they initiate into a three-slot buffer; on later dwells they sit at the final three
    /// indices (at or beyond outcome 250, including indices above 256) so accepted outcomes past
    /// the legacy cap must be indexed for association and update. Fillers are far clutter
    /// (accepted or rejected) that never gate against the real tracks.
    /// </summary>
    private static CcmOutcome[] BuildLargeOutcomeFrame(int outcomeCount, int acceptedFarFillers, double timeS, bool realAtStart)
    {
        CcmOutcome[] frame = new CcmOutcome[outcomeCount];
        int realStart = realAtStart ? 0 : outcomeCount - 3;
        int fillerStart = realAtStart ? 3 : 0;
        int fillerEnd = realAtStart ? outcomeCount : outcomeCount - 3;
        for (int i = fillerStart; i < fillerEnd; i++)
        {
            int ordinal = i - fillerStart;
            CcmOutcome far = MakeAccepted3D(FarClutterPosition(ordinal), default, default);
            frame[i] = ordinal < acceptedFarFillers ? far : far with { Accepted = false };
        }

        for (int j = 0; j < 3; j++)
        {
            frame[realStart + j] = TargetOutcome(j, timeS);
        }

        return frame;
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    [InlineData(16)]
    [InlineData(100)]
    [InlineData(256)]
    public void StepHandlesTrackCapacitiesWithModestAcceptedDetections(int trackCapacity)
    {
        const int targetCount = 3;
        int expectedActive = Math.Min(targetCount, trackCapacity);
        TrackSlot[] tracks = new TrackSlot[trackCapacity];
        TrackerConfig cfg = MakeConfig(trackCapacity, initM: 3, initN: 4);
        uint nextId = 1;

        for (int k = 0; k < 4; k++)
        {
            double t = k * 0.1;
            CcmOutcome[] outcomes = new CcmOutcome[targetCount];
            for (int j = 0; j < targetCount; j++)
            {
                outcomes[j] = TargetOutcome(j, t);
            }

            TrackerAndFusion.Step(tracks, outcomes, t, default, default, SensorCenterFreqHz, in cfg, ref nextId);

            Assert.Equal(expectedActive, CountActive(tracks));
            for (int slot = 0; slot < expectedActive; slot++)
            {
                TrackLifecycleState expectedState = k < 2 ? TrackLifecycleState.Tentative : TrackLifecycleState.Firm;
                Assert.Equal(expectedState, tracks[slot].State);
                Assert.Equal((uint)(slot + 1), tracks[slot].TrackId);
                Assert.Equal(TargetHint(slot), tracks[slot].LastTargetHint);
            }
        }

        Assert.Equal((uint)(expectedActive + 1), nextId);
        for (int slot = 0; slot < expectedActive; slot++)
        {
            Assert.Equal(0.3, tracks[slot].LastUpdateTimeS, 9);
            Assert.Equal(0.3, tracks[slot].LastDetectionTimeS, 9);

            OrdnanceTrackEstimate estimate = TrackerAndFusion.QueryOrdnanceTrackEstimate(
                tracks, tracks[slot].TrackId, 0.35, in cfg);
            Assert.True(estimate.Valid);
            double missM = Distance(estimate.PositionM, TargetPosition(slot, 0.3));
            Assert.InRange(missM, 0.0, 150.0);
        }

        for (int slot = expectedActive; slot < trackCapacity; slot++)
        {
            Assert.Equal(TrackLifecycleState.Dropped, tracks[slot].State);
            Assert.Equal(0u, tracks[slot].TrackId);
        }
    }

    [Theory]
    [InlineData(257, 0)]      // just past the removed 256 cap; all extras rejected
    [InlineData(300, 150)]    // 300 outcomes, mixed accepted far clutter and rejected outcomes
    [InlineData(300, 297)]    // 300 outcomes, all extras accepted far clutter
    [InlineData(2048, 1024)]  // 512-entity world scratch bound, mixed
    [InlineData(2048, 2045)]  // 512-entity world scratch bound, all extras accepted
    public void StepAcceptsLargeOutcomeBuffersAndUsesOutcomesPastLegacyCap(int outcomeCount, int acceptedFarFillers)
    {
        const int trackCapacity = 3;
        TrackSlot[] tracks = new TrackSlot[trackCapacity];
        TrackerConfig cfg = MakeConfig(trackCapacity, initM: 3, initN: 4);
        uint nextId = 1;

        // Dwell 0: real detections at indices 0..2 seed the three slots; fillers trail them.
        TrackerAndFusion.Step(
            tracks,
            BuildLargeOutcomeFrame(outcomeCount, acceptedFarFillers, 0.0, realAtStart: true),
            0.0,
            default,
            default,
            SensorCenterFreqHz,
            in cfg,
            ref nextId);

        Assert.Equal(3, CountActive(tracks));
        Assert.Equal(4u, nextId);
        for (int slot = 0; slot < trackCapacity; slot++)
        {
            Assert.Equal(TrackLifecycleState.Tentative, tracks[slot].State);
            Assert.Equal((uint)(slot + 1), tracks[slot].TrackId);
            Assert.Equal(TargetHint(slot), tracks[slot].LastTargetHint);
            Assert.Equal(0.0, tracks[slot].LastDetectionTimeS, 9);
        }

        // Later dwells: fillers lead, and the three real detections sit at the last indices
        // (>= 250; for 257+ outcomes index 256 and beyond is among them).
        for (int k = 1; k <= 3; k++)
        {
            double t = k * 0.1;
            TrackerAndFusion.Step(
                tracks,
                BuildLargeOutcomeFrame(outcomeCount, acceptedFarFillers, t, realAtStart: false),
                t,
                default,
                default,
                SensorCenterFreqHz,
                in cfg,
                ref nextId);

            Assert.Equal(3, CountActive(tracks));
            Assert.Equal(4u, nextId);
            for (int slot = 0; slot < trackCapacity; slot++)
            {
                TrackLifecycleState expectedState = k < 2 ? TrackLifecycleState.Tentative : TrackLifecycleState.Firm;
                Assert.Equal(expectedState, tracks[slot].State);
                Assert.Equal((uint)(slot + 1), tracks[slot].TrackId);
                Assert.Equal(TargetHint(slot), tracks[slot].LastTargetHint);
                Assert.Equal(t, tracks[slot].LastDetectionTimeS, 9);
                Assert.Equal(t, tracks[slot].LastUpdateTimeS, 9);
            }
        }

        for (int slot = 0; slot < trackCapacity; slot++)
        {
            OrdnanceTrackEstimate estimate = TrackerAndFusion.QueryOrdnanceTrackEstimate(
                tracks, tracks[slot].TrackId, 0.35, in cfg);
            Assert.True(estimate.Valid);
            double missM = Distance(estimate.PositionM, TargetPosition(slot, 0.3));
            Assert.InRange(missM, 0.0, 150.0);
        }
    }

    [Fact]
    public void StepFillsAll256SlotsIgnoresOverflowAndRecyclesDroppedSlots()
    {
        const int capacity = 256;
        TrackSlot[] tracks = new TrackSlot[capacity];
        TrackerConfig cfg = MakeConfig(capacity, initM: 1, initN: 2);
        uint nextId = 1;

        CcmOutcome[] burst = new CcmOutcome[capacity];
        for (int i = 0; i < capacity; i++)
        {
            double az = -1.2 + (2.4 * i / (capacity - 1));
            double range = 8_000.0 + (20.0 * (i % 64));
            double el = -0.3 + (0.6 * ((i * 37) % 64) / 63.0);
            double xy = range * Math.Cos(el);
            Vec3d pos = new(xy * Math.Cos(az), xy * Math.Sin(az), range * Math.Sin(el));
            burst[i] = MakeAccepted3D(pos, default, EntityHandle.Create((uint)(1000 + i), 1));
        }

        TrackerAndFusion.Step(tracks, burst, 0.0, default, default, SensorCenterFreqHz, in cfg, ref nextId);

        for (int i = 0; i < capacity; i++)
        {
            Assert.Equal(TrackLifecycleState.Firm, tracks[i].State);
            Assert.Equal((uint)(i + 1), tracks[i].TrackId);
        }

        Assert.Equal(capacity, CountActive(tracks));
        Assert.Equal(257u, nextId);

        // Related queries also accept a full 256-slot span and find the last slot.
        OrdnanceTrackEstimate lastEstimate = TrackerAndFusion.QueryOrdnanceTrackEstimate(tracks, tracks[255].TrackId, 0.05, in cfg);
        Assert.True(lastEstimate.Valid);
        var basket = new SeekerAcquisitionBasket(lastEstimate.PositionM, default, 20_000.0, 0.01, 0.05);
        Assert.Equal(256u, TrackerAndFusion.SelectBasketTrack(tracks, 0.05, default, in basket, in cfg));

        // With every slot occupied, an unassociated accepted detection cannot overflow or replace a track.
        CcmOutcome overflow = MakeAccepted3D(new Vec3d(-50_000.0, 20_000.0, 9_000.0), default, EntityHandle.Create(5000, 1));
        TrackerAndFusion.Step(tracks, [overflow], 0.1, default, default, SensorCenterFreqHz, in cfg, ref nextId);
        Assert.Equal(capacity, CountActive(tracks));
        Assert.Equal(257u, nextId);
        Assert.Equal(1u, tracks[0].TrackId);
        Assert.Equal(256u, tracks[255].TrackId);

        // Past the drop threshold every slot clears; ids are not reset.
        TrackerAndFusion.Step(tracks, [], 1.2, default, default, SensorCenterFreqHz, in cfg, ref nextId);
        Assert.Equal(0, CountActive(tracks));
        Assert.Equal(257u, nextId);

        // A fresh detection reuses slot 0 and continues the id sequence.
        CcmOutcome fresh = MakeAccepted3D(new Vec3d(10_000.0, 500.0, 5_000.0), default, EntityHandle.Create(5001, 1));
        TrackerAndFusion.Step(tracks, [fresh], 1.3, default, default, SensorCenterFreqHz, in cfg, ref nextId);
        Assert.Equal(1, CountActive(tracks));
        Assert.Equal(TrackLifecycleState.Firm, tracks[0].State);
        Assert.Equal(257u, tracks[0].TrackId);
        Assert.Equal(258u, nextId);
    }

    [Fact]
    public void StepStillRejectsTrackSpanAboveMaxTracksButNotLargeOutcomeSpans()
    {
        Assert.Equal(256, TrackerAndFusion.MaxTracks);
        TrackerConfig cfg = MakeConfig(TrackerAndFusion.MaxTracks);
        uint nextId = 1;

        TrackSlot[] tooManyTracks = new TrackSlot[TrackerAndFusion.MaxTracks + 1];
        CcmOutcome[] largeOutcomes = new CcmOutcome[TrackerAndFusion.MaxTracks + 1];

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            TrackerAndFusion.Step(tooManyTracks, [], 0.0, default, default, SensorCenterFreqHz, in cfg, ref nextId));
        Assert.Equal(1u, nextId);
        Assert.Equal(TrackLifecycleState.Dropped, tooManyTracks[0].State);
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            TrackerAndFusion.QueryOrdnanceTrackEstimate(tooManyTracks, 1u, 0.0, in cfg));
        var basket = new SeekerAcquisitionBasket(new Vec3d(1_000.0, 0.0, 0.0), default, 2_000.0, 0.2, 0.0);
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            TrackerAndFusion.SelectBasketTrack(tooManyTracks, 0.0, default, in basket, in cfg));

        // The outcome span is caller-bounded, not tied to MaxTracks: 257 non-accepted outcomes with
        // no tracks must validate and return without throwing or advancing nextTrackId.
        TrackerAndFusion.Step([], largeOutcomes, 0.0, default, default, SensorCenterFreqHz, in cfg, ref nextId);
        Assert.Equal(1u, nextId);
    }

    [Fact]
    public void StepScratchStaysBoundedForOutcomeSpansBeyondFormerStackAllocation()
    {
        // 262144 outcomes would have needed a 1 MiB stackalloc for the old index array.
        // Kernel scratch is now bounded by the track count, independent of outcome count.
        const int outcomeCount = 262144;
        const int trackCapacity = 3;
        CcmOutcome[] outcomes = new CcmOutcome[outcomeCount];
        TrackSlot[] tracks = new TrackSlot[trackCapacity];
        TrackerConfig cfg = MakeConfig(trackCapacity, initM: 3, initN: 4);
        uint nextId = 1;

        // First dwell: three real detections at the very start, followed by 262141 rejected outcomes.
        for (int j = 0; j < trackCapacity; j++)
        {
            outcomes[j] = TargetOutcome(j, 0.0);
        }

        TrackerAndFusion.Step(tracks, outcomes, 0.0, default, default, SensorCenterFreqHz, in cfg, ref nextId);
        Assert.Equal(trackCapacity, CountActive(tracks));
        Assert.Equal(4u, nextId);

        // Second dwell: the real detections sit at the final three indices, so association and
        // update must scan the entire outcome span before finding them.
        for (int j = 0; j < trackCapacity; j++)
        {
            outcomes[j] = default;
            outcomes[outcomeCount - trackCapacity + j] = TargetOutcome(j, 0.1);
        }

        TrackerAndFusion.Step(tracks, outcomes, 0.1, default, default, SensorCenterFreqHz, in cfg, ref nextId);
        Assert.Equal(trackCapacity, CountActive(tracks));
        Assert.Equal(4u, nextId);
        for (int slot = 0; slot < trackCapacity; slot++)
        {
            Assert.Equal(TrackLifecycleState.Tentative, tracks[slot].State);
            Assert.Equal((uint)(slot + 1), tracks[slot].TrackId);
            Assert.Equal(TargetHint(slot), tracks[slot].LastTargetHint);
            Assert.Equal(0.1, tracks[slot].LastDetectionTimeS, 9);
            Assert.Equal(0.1, tracks[slot].LastUpdateTimeS, 9);
        }
    }

    private static CcmOutcome[][] BuildAllocationFrames(int outcomeCount, int acceptedAngleLessFillers, int frameCount)
    {
        CcmOutcome[][] frames = new CcmOutcome[frameCount][];
        for (int f = 0; f < frameCount; f++)
        {
            double t = f * 0.1;
            CcmOutcome[] frame = new CcmOutcome[outcomeCount];
            for (int j = 0; j < 3 && j < outcomeCount; j++)
            {
                frame[j] = TargetOutcome(j, t);
            }

            for (int i = 3; i < outcomeCount; i++)
            {
                frame[i] = i - 3 < acceptedAngleLessFillers
                    ? MakeAngleLessOutcome()
                    : MakeAngleLessOutcome() with { Accepted = false };
            }

            frames[f] = frame;
        }

        return frames;
    }

    [Theory]
    [InlineData(1, 3, 0)]
    [InlineData(4, 3, 0)]
    [InlineData(16, 3, 0)]
    [InlineData(100, 3, 0)]
    [InlineData(256, 3, 0)]
    [InlineData(256, 300, 0)]
    [InlineData(256, 2048, 0)]
    [InlineData(3, 300, 150)]
    [InlineData(3, 2048, 1024)]
    [InlineData(4, 2048, 2045)]
    public void StepWarmedLoopAllocatesZeroHeapAndZeroGen0AtAllSizes(int trackCapacity, int outcomeCount, int acceptedAngleLessFillers)
    {
        const int warmFrames = 40;
        const int measuredFrames = 16;
        CcmOutcome[][] frames = BuildAllocationFrames(outcomeCount, acceptedAngleLessFillers, warmFrames + measuredFrames);
        TrackSlot[] tracks = new TrackSlot[trackCapacity];
        TrackerConfig cfg = MakeConfig(trackCapacity, initM: 3, initN: 4);
        uint nextId = 1;

        for (int f = 0; f < warmFrames; f++)
        {
            TrackerAndFusion.Step(tracks, frames[f], f * 0.1, default, default, SensorCenterFreqHz, in cfg, ref nextId);
        }

        Assert.Equal(Math.Min(3, trackCapacity), CountActive(tracks));

        int gen0Before = GC.CollectionCount(0);
        long allocBefore = GC.GetAllocatedBytesForCurrentThread();
        for (int f = warmFrames; f < warmFrames + measuredFrames; f++)
        {
            TrackerAndFusion.Step(tracks, frames[f], f * 0.1, default, default, SensorCenterFreqHz, in cfg, ref nextId);
        }

        long allocBytes = GC.GetAllocatedBytesForCurrentThread() - allocBefore;
        int gen0Delta = GC.CollectionCount(0) - gen0Before;
        Assert.Equal(0L, allocBytes);
        Assert.Equal(0, gen0Delta);
        Assert.Equal(Math.Min(3, trackCapacity), CountActive(tracks));
    }

    [Fact]
    public void OversizedDenseComponentUsesDeterministicGreedyFallbackWithoutHeapAllocation()
    {
        const int DenseCount = 40; // Above the exact Hungarian component bound of 32 tracks / 32 detections.
        const int SlotCapacity = 48;
        Vec3d[] positions = new Vec3d[DenseCount];
        for (int i = 0; i < DenseCount; i++)
        {
            positions[i] = new Vec3d(10_000.0 + ((i % 5) * 0.5), -20.0 + i, 5_000.0);
        }

        static CcmOutcome[] BuildFrame(Vec3d[] points)
        {
            CcmOutcome[] frame = new CcmOutcome[points.Length];
            for (int j = 0; j < points.Length; j++)
            {
                frame[j] = MakeAccepted3D(points[j], default, EntityHandle.Create((uint)(500 + j), 1));
            }

            return frame;
        }

        CcmOutcome[] seed = BuildFrame(positions);
        CcmOutcome[] dwell = BuildFrame(positions);
        TrackerConfig cfg = MakeConfig(SlotCapacity, initM: 1, initN: 2);
        TrackSlot[] tracks = new TrackSlot[SlotCapacity];
        uint nextId = 1;
        TrackerAndFusion.Step(tracks, seed, 0.0, default, default, SensorCenterFreqHz, in cfg, ref nextId);
        Assert.Equal(DenseCount + 1u, nextId);
        for (int i = 0; i < DenseCount; i++)
        {
            Assert.Equal(TrackLifecycleState.Firm, tracks[i].State);
        }

        // All 40 tracks and all 40 detections are mutually gated (dense component over both
        // bounds). The fallback greedy pass should pair each stationary track with its exact
        // zero-cost detection and update all 40 without initiating any extra track.
        TrackerAndFusion.Step(tracks, dwell, 0.1, default, default, SensorCenterFreqHz, in cfg, ref nextId);
        Assert.Equal(DenseCount + 1u, nextId);
        for (int i = 0; i < DenseCount; i++)
        {
            Assert.Equal(0.1, tracks[i].LastDetectionTimeS, 12);
            OrdnanceTrackEstimate estimate = TrackerAndFusion.QueryOrdnanceTrackEstimate(
                tracks, tracks[i].TrackId, 0.1, in cfg);
            Assert.True(estimate.Valid);
            Assert.InRange(estimate.PositionM.Y, positions[i].Y - 2.0, positions[i].Y + 2.0);
        }

        TrackSlot[] replay = new TrackSlot[SlotCapacity];
        uint replayNextId = 1;
        TrackerAndFusion.Step(replay, seed, 0.0, default, default, SensorCenterFreqHz, in cfg, ref replayNextId);
        TrackerAndFusion.Step(replay, dwell, 0.1, default, default, SensorCenterFreqHz, in cfg, ref replayNextId);
        Assert.Equal(tracks.AsSpan(0, DenseCount).ToArray(), replay.AsSpan(0, DenseCount).ToArray());
        Assert.Equal(nextId, replayNextId);

        const int WarmFrames = 3;
        const int MeasuredFrames = 8;
        for (int f = 0; f < WarmFrames; f++)
        {
            TrackerAndFusion.Step(tracks, dwell, 0.2 + (f * 0.01), default, default, SensorCenterFreqHz, in cfg, ref nextId);
        }

        int gen0Before = GC.CollectionCount(0);
        long allocBefore = GC.GetAllocatedBytesForCurrentThread();
        for (int f = 0; f < MeasuredFrames; f++)
        {
            TrackerAndFusion.Step(tracks, dwell, 0.3 + (f * 0.01), default, default, SensorCenterFreqHz, in cfg, ref nextId);
        }

        long allocBytes = GC.GetAllocatedBytesForCurrentThread() - allocBefore;
        Assert.Equal(0L, allocBytes);
        Assert.Equal(0, GC.CollectionCount(0) - gen0Before);
    }
}
