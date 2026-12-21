using System;
using SimCore;
using SimCore.Contracts;
using Xunit;

namespace SimTests;

/// <summary>
/// Low-level regression gates for the Phase 4D-2 hardening fixes in TrackerAndFusion:
/// source/state timestamp separation, non-applicable axis zeroing for non-IMM tiers, and
/// relinearization of the elevation Jacobian after the azimuth scalar update.
/// </summary>
public sealed class Phase4D2TrackerLowLevelTests
{
    private static TrackerConfig MakeImmConfig() => new()
    {
        InitM = 1,
        InitN = 1,
        CoastThresholdS = 2.0,
        DropThresholdS = 5.0,
        GateGamma = 25.0,
        DefaultAngleRangeM = 30_000.0,
        AccelDecayTauS = 1.5,
        MaxTracks = 16,
        Kind = RadarTrackerKind.ImmKalman,
        Imm = new ImmModelParams
        {
            CvProcessNoiseM2ps3 = 2.0,
            CaProcessNoiseM2ps5 = 100.0,
            TransitionCvToCv = 0.96,
            TransitionCaToCa = 0.92,
            InitialVelSigmaMps = 30.0,
            InitialAccelSigmaMps2 = 15.0,
        },
    };

    private static CovMatrix9 DiagCov9(double rx, double ry, double rz, double vVar, double aVar)
    {
        CovMatrix9 p = default;
        p[0] = rx;
        p[(1 * 9) + 1] = ry;
        p[(2 * 9) + 2] = rz;
        p[(3 * 9) + 3] = vVar;
        p[(4 * 9) + 4] = vVar;
        p[(5 * 9) + 5] = vVar;
        p[(6 * 9) + 6] = aVar;
        p[(7 * 9) + 7] = aVar;
        p[(8 * 9) + 8] = aVar;
        return p;
    }

    private static double ProjectPos(in CovMatrix9 p, Vec3d v)
    {
        double sum = 0.0;
        for (int r = 0; r < 3; r++)
        {
            double vr = r == 0 ? v.X : (r == 1 ? v.Y : v.Z);
            for (int c = 0; c < 3; c++)
            {
                double vc = c == 0 ? v.X : (c == 1 ? v.Y : v.Z);
                sum += vr * p[(r * 9) + c] * vc;
            }
        }

        return sum;
    }

    private static void AssertCov9Spd(in CovMatrix9 p)
    {
        for (int k = 0; k < 81; k++)
        {
            Assert.True(double.IsFinite(p[k]));
        }

        Span<double> l = stackalloc double[81];
        for (int i = 0; i < 9; i++)
        {
            for (int j = 0; j <= i; j++)
            {
                double sum = p[(i * 9) + j];
                for (int k = 0; k < j; k++)
                {
                    sum -= l[(i * 9) + k] * l[(j * 9) + k];
                }

                if (i == j)
                {
                    Assert.True(sum > 0.0 && double.IsFinite(sum));
                    l[(i * 9) + i] = Math.Sqrt(sum);
                }
                else
                {
                    l[(i * 9) + j] = sum / l[(j * 9) + j];
                }
            }
        }
    }

    private static Track3D MakeTrack(RadarTrackerKind kind, double timestampS = 1.0) => new()
    {
        TrackId = 7,
        Valid = true,
        State = TrackLifecycleState.Firm,
        Confidence = TrackConfidence.Nominal,
        SourceDomain = SensorDomain.Radar,
        MeasurementMask = MeasurementMask.Range | MeasurementMask.Azimuth | MeasurementMask.Elevation,
        HasValidRange = true,
        HasAcceleration = kind == RadarTrackerKind.ImmKalman,
        PositionM = new Vec3d(1_000, 2_000, 3_000),
        VelocityMps = new Vec3d(100, 20, 5),
        AccelerationMps2 = new Vec3d(3, 4, 5),
        Covariance = DiagCov9(100.0, 100.0, 100.0, 25.0, 9.0),
        ContributorMask = 0x5UL,
        LastFusedTick = 42U,
        TimestampTick = 100U,
        TimestampS = timestampS,
    };

    [Theory]
    [InlineData(RadarTrackerKind.AlphaBeta)]
    [InlineData(RadarTrackerKind.RawBlip)]
    public void WriteTrack3DZeroesNonApplicableTierAxesAndKeepsSourceTimestamp(RadarTrackerKind kind)
    {
        TrackerConfig cfg = MakeImmConfig() with { Kind = kind };
        Track3D track = MakeTrack(kind, timestampS: 1.0);
        TrackSlot slot = default;

        // State time may be newer than the true source timestamp (datalink fusion/adoption).
        TrackerAndFusion.WriteTrack3D(ref slot, in track, in cfg, 100U, stateTimeS: 2.0);
        Assert.Equal(2.0, slot.LastUpdateTimeS);
        Assert.Equal(1.0, slot.LastDetectionTimeS);
        Assert.Equal(TrackLifecycleState.Firm, slot.State);
        Assert.Equal(0x5UL, slot.ContributorMask);
        Assert.Equal(42U, slot.LastFusedTick);

        for (int axis = 0; axis < 3; axis++)
        {
            Assert.Equal(0.0, slot.CvState.X[6 + axis]);
            Assert.Equal(0.0, slot.CaState.X[6 + axis]);
            Assert.Equal(slot.CvState.X[axis], slot.CaState.X[axis]);
        }

        if (kind == RadarTrackerKind.RawBlip)
        {
            for (int axis = 0; axis < 3; axis++)
            {
                Assert.Equal(0.0, slot.CvState.X[3 + axis]);
                Assert.Equal(0.0, slot.CaState.X[3 + axis]);
            }
        }
        else
        {
            Assert.Equal(100.0, slot.CvState.X[3]);
            Assert.Equal(20.0, slot.CvState.X[4]);
            Assert.Equal(5.0, slot.CvState.X[5]);
            Assert.Equal(slot.CvState.X[3], slot.CaState.X[3]);
            Assert.Equal(slot.CvState.X[4], slot.CaState.X[4]);
            Assert.Equal(slot.CvState.X[5], slot.CaState.X[5]);
        }

#if SIM_INVARIANTS
        TrackerAndFusion.AssertTrackInvariants(in slot, kind);
#endif

        // The normal Step path also runs the invariant assertions under SIM_INVARIANTS; a
        // nonzero stale velocity/acceleration on a lower tier would throw here.
        TrackSlot[] tracks = [slot];
        uint nextTrackId = 8U;
        TrackerAndFusion.Step(
            tracks,
            ReadOnlySpan<CcmOutcome>.Empty,
            currentTimeS: 2.0,
            sensorPosM: default,
            sensorVelMps: default,
            sensorCenterFreqHz: 1.0e10,
            in cfg,
            ref nextTrackId);
        Assert.NotEqual(TrackLifecycleState.Dropped, tracks[0].State);
        Assert.Equal(1.0, tracks[0].LastDetectionTimeS);
        Assert.Equal(2.0, tracks[0].LastUpdateTimeS);
        Assert.Equal(0.0, tracks[0].CvState.X[6]);
        Assert.Equal(0.0, tracks[0].CvState.X[7]);
        Assert.Equal(0.0, tracks[0].CvState.X[8]);
    }

    [Fact]
    public void ApplyBearingOnlyUpdateRelinearizesElevationAfterAzimuthUpdate()
    {
        TrackerConfig cfg = MakeImmConfig();
        Track3D initial = new()
        {
            TrackId = 9,
            Valid = true,
            State = TrackLifecycleState.Firm,
            Confidence = TrackConfidence.Nominal,
            SourceDomain = SensorDomain.Radar,
            MeasurementMask = MeasurementMask.Range | MeasurementMask.Azimuth | MeasurementMask.Elevation,
            HasValidRange = true,
            HasAcceleration = true,
            PositionM = new Vec3d(2_000, 10_000, 1_500),
            VelocityMps = default,
            AccelerationMps2 = default,
            Covariance = DiagCov9(2_500.0, 2_500.0, 2_500.0, 100.0, 25.0),
            TimestampS = 0.0,
        };
        TrackSlot slot = default;
        TrackerAndFusion.WriteTrack3D(ref slot, in initial, in cfg, 0U);
        Track3D before = TrackerAndFusion.QueryTrack3D(in slot, in cfg, 0.0, 0U);
        Vec3d sensorPos = default;
        Vec3d initialRel = before.PositionM;
        double initialRange = Math.Sqrt((initialRel.X * initialRel.X) + (initialRel.Y * initialRel.Y) + (initialRel.Z * initialRel.Z));
        Vec3d initialLos = new(initialRel.X / initialRange, initialRel.Y / initialRange, initialRel.Z / initialRange);
        double radialBefore = ProjectPos(in before.Covariance, initialLos);

        // Large azimuth innovation moves the cross-range position materially, so the old
        // pre-azimuth rel vector gives a materially wrong elevation Jacobian and prediction.
        const double measuredAzRad = 0.02;
        const double measuredElRad = 0.30;
        Assert.True(TrackerAndFusion.ApplyBearingOnlyUpdate(
            ref slot,
            sensorPos,
            measuredAzRad,
            measuredElRad,
            hasElevation: true,
            azSigmaRad: 0.001,
            elSigmaRad: 0.001,
            timeS: 0.0,
            in cfg));

        Track3D after = TrackerAndFusion.QueryTrack3D(in slot, in cfg, 0.0, 0U);
        Vec3d rel = after.PositionM;
        double actualEl = Math.Atan2(rel.Z, Math.Sqrt((rel.X * rel.X) + (rel.Y * rel.Y)));
        double initialAz = Math.Atan2(before.PositionM.Y, before.PositionM.X);
        Assert.True(Math.Abs(TriangulationKernel.WrapAngle(initialAz - measuredAzRad)) > 0.1,
            "Geometry must start with a large azimuth correction so the elevation relinearization is non-trivial.");
        Assert.InRange(Math.Abs(TriangulationKernel.WrapAngle(actualEl - measuredElRad)), 0.0, 0.05);

        double radialAfter = ProjectPos(in after.Covariance, initialLos);
        Assert.True(Math.Abs(radialAfter - radialBefore) <= 1e-8 * Math.Max(1.0, radialBefore),
            $"Radial variance must stay intact: before={radialBefore} after={radialAfter}");
        AssertCov9Spd(in after.Covariance);
        Assert.Equal(0.30, slot.LastElRad, 12);
        Assert.Equal(0.02, slot.LastAzRad, 12);
        Assert.Equal(0.0, slot.LastUpdateTimeS);
        Assert.Equal(0.0, slot.LastDetectionTimeS);
    }
}
