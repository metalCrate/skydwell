using System;
using System.Collections.Generic;
using System.IO;
using SimCli;
using SimCore;
using SimCore.Contracts;
using Xunit;

namespace SimTests;

public sealed class TrackerFusionTests
{
    private const double Dt = 1.0 / 120.0;

    private static TrackerConfig MakeConfig(byte initM = 3, byte initN = 4) => new()
    {
        InitM = initM,
        InitN = initN,
        CoastThresholdS = 0.25,
        DropThresholdS = 1.0,
        GateGamma = 25.0,
        DefaultAngleRangeM = 15_000.0,
        AccelDecayTauS = 2.0,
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
        double lambda = RfMath.SpeedOfLightMps / 10.0e9;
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

    [Fact]
    public void MOfNInitiationRejectsFalseAlarmsAndPromotesRealTargets()
    {
        TrackSlot[] tracks = new TrackSlot[16];
        TrackerConfig cfg = MakeConfig(initM: 3, initN: 4);
        uint nextId = 1;

        // Dwell 0: 1 real target + 1 isolated false alarm
        CcmOutcome[] d0 =
        [
            MakeAccepted3D(new Vec3d(10_000, 0, 5000), new Vec3d(-250, 0, 0), EntityHandle.Create(2, 1)),
            MakeAccepted3D(new Vec3d(12_000, 4000, 5000), default, EntityHandle.Create(99, 1)),
        ];
        TrackerAndFusion.Step(tracks, d0, 0.0, default, default, 10.0e9, in cfg, ref nextId);
        Assert.Equal(TrackLifecycleState.Tentative, tracks[0].State);
        Assert.Equal(TrackLifecycleState.Tentative, tracks[1].State);
        Assert.False(TrackerAndFusion.QueryOrdnanceTrackEstimate(tracks, tracks[0].TrackId, 0.0, in cfg).Valid);

        // Dwells 1..3: only real target hits
        for (int k = 1; k <= 3; k++)
        {
            double t = k * 0.1;
            CcmOutcome[] dk = [MakeAccepted3D(new Vec3d(10_000 - (250 * t), 0, 5000), new Vec3d(-250, 0, 0), EntityHandle.Create(2, 1))];
            TrackerAndFusion.Step(tracks, dk, t, default, default, 10.0e9, in cfg, ref nextId);
        }

        Assert.Equal(TrackLifecycleState.Firm, tracks[0].State);
        Assert.Equal(TrackLifecycleState.Dropped, tracks[1].State); // false alarm dropped after 4-dwell window
        Assert.True(TrackerAndFusion.QueryOrdnanceTrackEstimate(tracks, tracks[0].TrackId, 0.35, in cfg).Valid);
    }

    [Fact]
    public void GnnMaintainsCrossingTargetsAndImmSwitchesDuring5GManeuver()
    {
        TrackSlot[] tracks = new TrackSlot[16];
        TrackerConfig cfg = MakeConfig(initM: 2, initN: 3);
        uint nextId = 1;

        // Crossing targets: A moves along +Y, B moves along -Y, crossing near x=20000, y=0 at t=2.0 s
        uint idA = 0;
        uint idB = 0;
        for (int k = 0; k < 40; k++)
        {
            double t = k * 0.1;
            var posA = new Vec3d(20_000, -400 + (200 * t), 5000);
            var posB = new Vec3d(20_500, 400 - (200 * t), 5200);
            CcmOutcome[] outs =
            [
                MakeAccepted3D(posA, new Vec3d(0, 200, 0), EntityHandle.Create(10, 1), rangeSigmaM: 3.0, angleSigmaRad: 0.001),
                MakeAccepted3D(posB, new Vec3d(0, -200, 0), EntityHandle.Create(11, 1), rangeSigmaM: 3.0, angleSigmaRad: 0.001),
            ];
            TrackerAndFusion.Step(tracks, outs, t, default, default, 10.0e9, in cfg, ref nextId);
            if (k == 1)
            {
                idA = tracks[0].TrackId;
                idB = tracks[1].TrackId;
            }
        }

        Assert.NotEqual(0u, idA);
        Assert.NotEqual(0u, idB);
        Assert.Equal(idA, tracks[0].TrackId);
        Assert.Equal(idB, tracks[1].TrackId);
        Assert.True(tracks[0].ModeProbCv > tracks[0].ModeProbCa);

        // 5 G maneuver on Track A (a_x = -49.05 m/s^2 for 3.0 s), then resume steady flight
        double tBase = 4.0;
        var p = new Vec3d(20_000, 400, 5000);
        var v = new Vec3d(0, 200, 0);
        double maxCaProb = 0.0;
        for (int k = 0; k < 30; k++)
        {
            double t = tBase + (k * 0.1);
            var a = new Vec3d(-49.05, 0, 0);
            p = new Vec3d(p.X + (v.X * 0.1) + (a.X * 0.005), p.Y + (v.Y * 0.1) + (a.Y * 0.005), p.Z + (v.Z * 0.1) + (a.Z * 0.005));
            v = new Vec3d(v.X + (a.X * 0.1), v.Y + (a.Y * 0.1), v.Z + (a.Z * 0.1));
            TrackerAndFusion.Step(tracks, [MakeAccepted3D(p, v, EntityHandle.Create(10, 1), 1.0, 0.0002)], t, default, default, 10.0e9, in cfg, ref nextId);
            if (tracks[0].ModeProbCa > maxCaProb)
            {
                maxCaProb = tracks[0].ModeProbCa;
            }
        }

        Assert.True(maxCaProb > 0.5, $"Expected IMM CA mode probability > 0.5 during 5G turn, got {maxCaProb:F3}.");

        // Resume steady CV flight: CV mode probability recovers above CA
        for (int k = 0; k < 40; k++)
        {
            double t = 7.0 + (k * 0.1);
            p = new Vec3d(p.X + (v.X * 0.1), p.Y + (v.Y * 0.1), p.Z + (v.Z * 0.1));
            TrackerAndFusion.Step(tracks, [MakeAccepted3D(p, v, EntityHandle.Create(10, 1), 1.0, 0.0002)], t, default, default, 10.0e9, in cfg, ref nextId);
        }

        Assert.True(tracks[0].ModeProbCv > tracks[0].ModeProbCa, $"Expected CV mode to recover above CA, got CV={tracks[0].ModeProbCv:F3}, CA={tracks[0].ModeProbCa:F3}.");
    }

    [Fact]
    public void GlobalGnnResolvesAntiSwapByMaximumCardinalityAndMinimumTotalCost()
    {
        TrackSlot[] tracks = new TrackSlot[8];
        TrackerConfig cfg = MakeConfig(initM: 1, initN: 2);
        uint nextId = 1;

        // Dwell 0: two stationary firm tracks 170 m apart in cross-range.
        var t0Pos = new Vec3d(10_000.0, 0.0, 5000.0);
        var t1Pos = new Vec3d(10_000.0, 170.0, 5000.0);
        TrackerAndFusion.Step(
            tracks,
            [
                MakeAccepted3D(t0Pos, default, EntityHandle.Create(20, 1)),
                MakeAccepted3D(t1Pos, default, EntityHandle.Create(21, 1)),
            ],
            0.0,
            default,
            default,
            10.0e9,
            in cfg,
            ref nextId);
        Assert.Equal(TrackLifecycleState.Firm, tracks[0].State);
        Assert.Equal(TrackLifecycleState.Firm, tracks[1].State);
        uint track0Id = tracks[0].TrackId;
        uint track1Id = tracks[1].TrackId;

        // Dwell 1 anti-swap geometry (costs are three-dimensional Mahalanobis d^2):
        //   T0->D0 (~3.0, gated)   T0->D1 (~1.1, gated, the single cheapest edge)
        //   T1->D0 (>25, forbidden) T1->D1 (~23.8, gated)
        // Legacy greedy takes T0->D1 first and then T1->D0 is out of gate, leaving one
        // detection unassociated (cardinality 1, total cost ~0.1). The global solver
        // must reject that locally cheapest edge and choose T0->D0 + T1->D1
        // (cardinality 2, total cost ~26.8): maximum cardinality outranks local cost.
        var d0Pos = new Vec3d(10_000.0, -50.0, 5000.0);
        var d1Pos = new Vec3d(10_000.0, 30.0, 5000.0);
        TrackerAndFusion.Step(
            tracks,
            [
                MakeAccepted3D(d0Pos, default, EntityHandle.Create(30, 1)),
                MakeAccepted3D(d1Pos, default, EntityHandle.Create(31, 1)),
            ],
            0.1,
            default,
            default,
            10.0e9,
            in cfg,
            ref nextId);

        Assert.Equal(0.1, tracks[0].LastDetectionTimeS, 12);
        Assert.Equal(0.1, tracks[1].LastDetectionTimeS, 12);
        Assert.Equal(track0Id, tracks[0].TrackId);
        Assert.Equal(track1Id, tracks[1].TrackId);
        // T0 must have consumed the farther D0 and T1 the nearer D1: no identity swap.
        OrdnanceTrackEstimate e0 = TrackerAndFusion.QueryOrdnanceTrackEstimate(tracks, track0Id, 0.1, in cfg);
        OrdnanceTrackEstimate e1 = TrackerAndFusion.QueryOrdnanceTrackEstimate(tracks, track1Id, 0.1, in cfg);
        Assert.True(e0.Valid && e1.Valid);
        Assert.True(Math.Abs(e0.PositionM.Y - d0Pos.Y) < Math.Abs(e0.PositionM.Y - d1Pos.Y),
            $"Track 0 estimate y={e0.PositionM.Y:F2} should be posterior to D0 y=-50, not D1 y=30.");
        Assert.True(Math.Abs(e1.PositionM.Y - d1Pos.Y) < Math.Abs(e1.PositionM.Y - d0Pos.Y),
            $"Track 1 estimate y={e1.PositionM.Y:F2} should be posterior to D1 y=30, not D0 y=-50.");

        // Replaying the identical dwell from identical initial tracks is deterministic.
        TrackSlot[] replay = new TrackSlot[8];
        uint replayId = 1;
        for (int cycle = 0; cycle < 2; cycle++)
        {
            CcmOutcome[] dwell = cycle == 0
                ?
                [
                    MakeAccepted3D(t0Pos, default, EntityHandle.Create(20, 1)),
                    MakeAccepted3D(t1Pos, default, EntityHandle.Create(21, 1)),
                ]
                :
                [
                    MakeAccepted3D(d0Pos, default, EntityHandle.Create(30, 1)),
                    MakeAccepted3D(d1Pos, default, EntityHandle.Create(31, 1)),
                ];
            TrackerAndFusion.Step(replay, dwell, cycle * 0.1, default, default, 10.0e9, in cfg, ref replayId);
        }

        Assert.Equal(tracks.AsSpan(0, 2).ToArray(), replay.AsSpan(0, 2).ToArray());
        Assert.Equal(nextId, replayId);
    }

    [Fact]
    public void HandlesHojAngleOnlyVelocityOnlyCoastToDropAndBoundedExtrapolation()
    {
        TrackSlot[] tracks = new TrackSlot[8];
        TrackerConfig cfg = MakeConfig(initM: 2, initN: 3);
        uint nextId = 1;

        // 1. Pure AngleOnlyStrobe initiation & tracking
        for (int k = 0; k < 3; k++)
        {
            var strobe = new CcmOutcome
            {
                Accepted = true,
                HojFallback = true,
                Detection = new RfDetection
                {
                    Source = EntityHandle.Create(1, 1),
                    Target = EntityHandle.Create(5, 1),
                    Kind = RfMeasurementKind.AngleOnlyStrobe,
                    Mask = MeasurementMask.Azimuth | MeasurementMask.Elevation,
                    Band = RfBand.X,
                    AzRad = 0.25 + (k * 0.01),
                    ElRad = 0.05,
                    AngleSigmaRad = 0.01,
                },
            };
            TrackerAndFusion.Step(tracks, [strobe], k * 0.1, default, default, 10.0e9, in cfg, ref nextId);
        }

        Assert.Equal(TrackLifecycleState.Firm, tracks[0].State);
        Assert.True(tracks[0].IsAngleOnly);
        Assert.Equal(0.27, tracks[0].LastAzRad, 6);

        // 2. Firm 3D track updated with VelocityAngleOnly / AngleOnlyStrobe preserves 3D range
        uint id3d = 0;
        for (int k = 0; k < 3; k++)
        {
            double t = 0.3 + (k * 0.1);
            TrackerAndFusion.Step(tracks, [MakeAccepted3D(new Vec3d(30_000 - (200 * (k * 0.1)), 0, 5000), new Vec3d(-200, 0, 0), EntityHandle.Create(6, 1))], t, default, default, 10.0e9, in cfg, ref nextId);
            id3d = tracks[1].TrackId;
        }

        OrdnanceTrackEstimate beforeHoj = TrackerAndFusion.QueryOrdnanceTrackEstimate(tracks, id3d, 0.5, in cfg);
        Assert.True(beforeHoj.Valid);
        double beforeRange = Math.Sqrt((beforeHoj.PositionM.X * beforeHoj.PositionM.X) + (beforeHoj.PositionM.Y * beforeHoj.PositionM.Y) + (beforeHoj.PositionM.Z * beforeHoj.PositionM.Z));

        var vsDet = new CcmOutcome
        {
            Accepted = true,
            Detection = new RfDetection
            {
                Source = EntityHandle.Create(1, 1),
                Target = EntityHandle.Create(6, 1),
                Kind = RfMeasurementKind.VelocityAngleOnly,
                Mask = MeasurementMask.Azimuth | MeasurementMask.Elevation | MeasurementMask.Doppler,
                Band = RfBand.X,
                AzRad = 0.02,
                ElRad = Math.Atan2(5000, 29_940),
                DopplerHz = (2.0 * 200.0) / (RfMath.SpeedOfLightMps / 10.0e9),
                AngleSigmaRad = 0.005,
                DopplerSigmaHz = 100.0,
            },
        };
        TrackerAndFusion.Step(tracks, [vsDet], 0.6, default, default, 10.0e9, in cfg, ref nextId);
        OrdnanceTrackEstimate afterVs = TrackerAndFusion.QueryOrdnanceTrackEstimate(tracks, id3d, 0.6, in cfg);
        double afterRange = Math.Sqrt((afterVs.PositionM.X * afterVs.PositionM.X) + (afterVs.PositionM.Y * afterVs.PositionM.Y) + (afterVs.PositionM.Z * afterVs.PositionM.Z));
        Assert.InRange(Math.Abs(afterRange - beforeRange), 0.0, 250.0);
        Assert.Equal(0.02, tracks[1].LastAzRad, 6);

        // Non-Doppler AngleOnlyStrobe update on the same Firm 3D track also preserves 3D range
        var hojUpdate = new CcmOutcome
        {
            Accepted = true,
            HojFallback = true,
            Detection = new RfDetection
            {
                Source = EntityHandle.Create(1, 1),
                Target = EntityHandle.Create(6, 1),
                Kind = RfMeasurementKind.AngleOnlyStrobe,
                Mask = MeasurementMask.Azimuth | MeasurementMask.Elevation,
                Band = RfBand.X,
                AzRad = 0.022,
                ElRad = Math.Atan2(5000, 29_940),
                AngleSigmaRad = 0.005,
            },
        };
        TrackerAndFusion.Step(tracks, [hojUpdate], 0.7, default, default, 10.0e9, in cfg, ref nextId);
        OrdnanceTrackEstimate afterHoj = TrackerAndFusion.QueryOrdnanceTrackEstimate(tracks, id3d, 0.7, in cfg);
        double afterHojRange = Math.Sqrt((afterHoj.PositionM.X * afterHoj.PositionM.X) + (afterHoj.PositionM.Y * afterHoj.PositionM.Y) + (afterHoj.PositionM.Z * afterHoj.PositionM.Z));
        Assert.InRange(Math.Abs(afterHojRange - afterRange), 0.0, 250.0);
        Assert.Equal(0.022, tracks[1].LastAzRad, 6);

        // 3. Coast-to-drop & stale-query rejection
        TrackerAndFusion.Step(tracks, [], 1.05, default, default, 10.0e9, in cfg, ref nextId);
        Assert.Equal(TrackLifecycleState.Coasting, tracks[1].State);
        OrdnanceTrackEstimate coastEst = TrackerAndFusion.QueryOrdnanceTrackEstimate(tracks, id3d, 1.25, in cfg);
        Assert.True(coastEst.Valid);
        Assert.False(TrackerAndFusion.QueryOrdnanceTrackEstimate(tracks, id3d, 2.0, in cfg).Valid); // past DropThresholdS without Step

        TrackerAndFusion.Step(tracks, [], 1.8, default, default, 10.0e9, in cfg, ref nextId);
        Assert.Equal(TrackLifecycleState.Dropped, tracks[1].State);
        Assert.False(TrackerAndFusion.QueryOrdnanceTrackEstimate(tracks, id3d, 1.8, in cfg).Valid);
    }

    [Fact]
    public void Review357FixesHoldAcrossGatingValidationMaskInitAndDecay()
    {
        TrackerConfig cfg = MakeConfig(initM: 2, initN: 3);

        // F2: Angle-only Mahalanobis gating uses P + R at both el=0 and high elevation (el=1.2 rad with cos(el) scaling)
        TrackSlot[] aoTracks = new TrackSlot[4];
        uint nextId = 1;
        var ao0 = new CcmOutcome
        {
            Accepted = true,
            Detection = new RfDetection { Kind = RfMeasurementKind.AngleOnlyStrobe, Mask = MeasurementMask.Azimuth | MeasurementMask.Elevation, Band = RfBand.X, AzRad = 0.0, ElRad = 1.2, AngleSigmaRad = 0.01 },
        };
        TrackerAndFusion.Step(aoTracks, [ao0], 0.0, default, default, 10.0e9, in cfg, ref nextId);
        TrackerAndFusion.Step(aoTracks, [ao0 with { Detection = ao0.Detection with { AzRad = 0.06 } }], 0.1, default, default, 10.0e9, in cfg, ref nextId);
        Assert.Equal(TrackLifecycleState.Firm, aoTracks[0].State);
        Assert.Equal(TrackLifecycleState.Dropped, aoTracks[1].State);

        // F3 (Recheck #360 & #363 F2): Non-finite track state/covariance or invalid mode probabilities are rejected
        aoTracks[0].CvState.X[0] = double.NaN;
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            TrackerAndFusion.QueryOrdnanceTrackEstimate(aoTracks, aoTracks[0].TrackId, 0.1, in cfg));
        aoTracks[0].CvState.X[0] = 1000.0;

        aoTracks[0].ModeProbCv = 2.0;
        aoTracks[0].ModeProbCa = -1.0;
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            TrackerAndFusion.QueryOrdnanceTrackEstimate(aoTracks, aoTracks[0].TrackId, 0.1, in cfg));

        // #366 F1: Tolerance matches SIM_INVARIANTS (1e-9) so 4e-7 error is rejected upfront by both Step and Query
        aoTracks[0].ModeProbCv = 0.5 + 6e-7;
        aoTracks[0].ModeProbCa = 0.5 - 2e-7;
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            TrackerAndFusion.QueryOrdnanceTrackEstimate(aoTracks, aoTracks[0].TrackId, 0.1, in cfg));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            TrackerAndFusion.Step(aoTracks, [], 0.2, default, default, 10.0e9, in cfg, ref nextId));
        aoTracks[0].ModeProbCv = 0.5;
        aoTracks[0].ModeProbCa = 0.5;

        // F3 & F8: Upfront validation prevents partial mutation and rejects nextTrackId == 0 and NaN timestamps
        uint zeroId = 0;
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            TrackerAndFusion.Step(aoTracks, [], 0.2, default, default, 10.0e9, in cfg, ref zeroId));

        aoTracks[1] = aoTracks[0] with { TrackId = 99, LastUpdateTimeS = 10.0 };
        double x0Before = aoTracks[0].CvState.X[0];
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            TrackerAndFusion.Step(aoTracks, [], 0.2, default, default, 10.0e9, in cfg, ref nextId));
        Assert.Equal(x0Before, aoTracks[0].CvState.X[0]); // no partial mutation of slot 0!

        aoTracks[1] = default;
        aoTracks[0].LastDetectionTimeS = double.NaN;
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            TrackerAndFusion.QueryOrdnanceTrackEstimate(aoTracks, aoTracks[0].TrackId, 0.2, in cfg));

        // F5: InitializeTrack preserves LastRangeRateMps on first Full3D + Doppler detection
        TrackSlot[] dopTracks = new TrackSlot[2];
        CcmOutcome firstDop = MakeAccepted3D(new Vec3d(10_000, 0, 5000), new Vec3d(-250, 0, 0), EntityHandle.Create(7, 1));
        TrackerAndFusion.Step(dopTracks, [firstDop], 0.0, default, default, 10.0e9, in cfg, ref nextId);
        Assert.True(dopTracks[0].LastRangeRateMps < -200.0);

        // F6: H-M-M-H (M=3, N=4) leaves dropped slot completely clean (no ModeProb = 0.5 residue)
        TrackSlot[] mnTracks = new TrackSlot[2];
        TrackerConfig mnCfg = MakeConfig(initM: 3, initN: 4);
        CcmOutcome hit = MakeAccepted3D(new Vec3d(10_000, 0, 5000), default, EntityHandle.Create(8, 1));
        TrackerAndFusion.Step(mnTracks, [hit], 0.0, default, default, 10.0e9, in mnCfg, ref nextId);
        TrackerAndFusion.Step(mnTracks, [], 0.1, default, default, 10.0e9, in mnCfg, ref nextId);
        TrackerAndFusion.Step(mnTracks, [], 0.2, default, default, 10.0e9, in mnCfg, ref nextId);
        TrackerAndFusion.Step(mnTracks, [hit], 0.3, default, default, 10.0e9, in mnCfg, ref nextId);
        Assert.Equal(TrackLifecycleState.Dropped, mnTracks[0].State);
        Assert.Equal(0.0, mnTracks[0].ModeProbCv);

        // F7, #360 F2, #363 F1/F3/F5: Partial masks, Doppler gating, and true Range-only update verification
        CcmOutcome noAngles = hit with { Detection = hit.Detection with { Mask = MeasurementMask.Range } };
        TrackerAndFusion.Step(mnTracks, [noAngles], 0.4, default, default, 10.0e9, in mnCfg, ref nextId);
        Assert.Equal(TrackLifecycleState.Dropped, mnTracks[0].State);

        // Promote dopTracks[0] to Firm at t=0.1, then reject inconsistent Doppler and accept Range-only & Range|Azimuth updates
        CcmOutcome secondDop = MakeAccepted3D(new Vec3d(10_000 - 25.0, 0, 5000), new Vec3d(-250, 0, 0), EntityHandle.Create(7, 1));
        TrackerAndFusion.Step(dopTracks, [secondDop], 0.1, default, default, 10.0e9, in cfg, ref nextId);
        Assert.Equal(TrackLifecycleState.Firm, dopTracks[0].State);

        CcmOutcome badDoppler = secondDop with { Detection = secondDop.Detection with { DopplerHz = 1e6, DopplerSigmaHz = 1.0 } };
        TrackerAndFusion.Step(dopTracks, [badDoppler], 0.15, default, default, 10.0e9, in cfg, ref nextId);
        Assert.Equal(0.1, dopTracks[0].LastDetectionTimeS, 6); // rejected by Doppler gate!
        Assert.InRange(dopTracks[0].CvState.X[3], -350.0, -150.0);
        Assert.Equal(TrackLifecycleState.Tentative, dopTracks[1].State); // unassociated Full3D seeded slot 1 instead
        dopTracks[1] = default;

        CcmOutcome rangeOnlyUpdate = secondDop with { Detection = secondDop.Detection with { Mask = MeasurementMask.Range, RangeM = secondDop.Detection.RangeM - 10.0, RangeSigmaM = 1.0 } };
        TrackerAndFusion.Step(dopTracks, [rangeOnlyUpdate], 0.2, default, default, 10.0e9, in cfg, ref nextId);
        Assert.Equal(0.2, dopTracks[0].LastDetectionTimeS, 6);
        Assert.Equal(TrackLifecycleState.Firm, dopTracks[0].State);
        Assert.Equal(TrackLifecycleState.Dropped, dopTracks[1].State);

        CcmOutcome rangeAzUpdate = secondDop with { Detection = secondDop.Detection with { Mask = MeasurementMask.Range | MeasurementMask.Azimuth, RangeM = secondDop.Detection.RangeM - 20.0, AzRad = 0.01 } };
        TrackerAndFusion.Step(dopTracks, [rangeAzUpdate], 0.3, default, default, 10.0e9, in cfg, ref nextId);
        Assert.Equal(0.3, dopTracks[0].LastDetectionTimeS, 6);
        Assert.Equal(0.01, dopTracks[0].LastAzRad, 6);
        Assert.True(Math.Abs(dopTracks[0].CvState.X[1]) > 10.0);

        // F9: Non-zero acceleration decays as a_0 * exp(-dt / tau) in QueryOrdnanceTrackEstimate
        TrackSlot[] accTracks = new TrackSlot[2];
        var p = new Vec3d(20_000, 0, 5000);
        var v = new Vec3d(0, 200, 0);
        var a = new Vec3d(-49.05, 0, 0);
        for (int k = 0; k < 25; k++)
        {
            double t = k * 0.1;
            p = new Vec3d(p.X + (v.X * 0.1) + (a.X * 0.005), p.Y + (v.Y * 0.1) + (a.Y * 0.005), p.Z);
            v = new Vec3d(v.X + (a.X * 0.1), v.Y, v.Z);
            TrackerAndFusion.Step(accTracks, [MakeAccepted3D(p, v, EntityHandle.Create(9, 1), 1.0, 0.0002)], t, default, default, 10.0e9, in cfg, ref nextId);
        }

        double tLast = 24 * 0.1;
        OrdnanceTrackEstimate e0 = TrackerAndFusion.QueryOrdnanceTrackEstimate(accTracks, accTracks[0].TrackId, tLast, in cfg);
        OrdnanceTrackEstimate eDecay = TrackerAndFusion.QueryOrdnanceTrackEstimate(accTracks, accTracks[0].TrackId, tLast + 0.5, in cfg);
        Assert.True(Math.Abs(e0.AccelerationMps2.X) > 5.0);
        Assert.Equal(e0.AccelerationMps2.X * Math.Exp(-0.5 / cfg.AccelDecayTauS), eDecay.AccelerationMps2.X, 6);

        // Redteam #7 & #8: Nctr late-upgrade without downgrading, and RfBand.K / RfBand.W Doppler lookup
        TrackSlot[] nctrTracks = new TrackSlot[2];
        CcmOutcome noneNctr = MakeAccepted3D(new Vec3d(10_000, 0, 5000), new Vec3d(-250, 0, 0), EntityHandle.Create(12, 1));
        TrackerAndFusion.Step(nctrTracks, [noneNctr], 0.0, default, default, 10.0e9, in cfg, ref nextId);
        Assert.Equal(NctrKind.None, nctrTracks[0].Nctr);

        CcmOutcome jemHit = noneNctr with { Detection = noneNctr.Detection with { Nctr = NctrKind.JetEngineModulation } };
        TrackerAndFusion.Step(nctrTracks, [jemHit], 0.1, default, default, 10.0e9, in cfg, ref nextId);
        Assert.Equal(NctrKind.JetEngineModulation, nctrTracks[0].Nctr);

        TrackerAndFusion.Step(nctrTracks, [noneNctr], 0.2, default, default, 10.0e9, in cfg, ref nextId);
        Assert.Equal(NctrKind.JetEngineModulation, nctrTracks[0].Nctr);

        TrackSlot[] wTracks = new TrackSlot[2];
        double lambdaW = RfMath.SpeedOfLightMps / 94.0e9;
        CcmOutcome wBandDet = noneNctr with
        {
            Detection = noneNctr.Detection with
            {
                Band = RfBand.W,
                CenterFrequencyHz = 94.0e9,
                DopplerHz = (2.0 * 300.0) / lambdaW,
            },
        };
        TrackerAndFusion.Step(wTracks, [wBandDet], 0.0, default, default, 10.0e9, in cfg, ref nextId);
        Assert.Equal(-300.0, wTracks[0].LastRangeRateMps, 6);
    }

    [Fact]
    public void TrackerDopplerPrefersDetectionCenterThenSensorCenterOverBandDefaults()
    {
        TrackerConfig cfg = MakeConfig(initM: 1, initN: 2);
        uint nextId = 1;
        CcmOutcome baseDet = MakeAccepted3D(new Vec3d(10_000, 0, 5000), new Vec3d(-250, 0, 0), EntityHandle.Create(21, 1));

        // Detection center frequency wins over both the 10 GHz sensor center and the X-band default.
        const double detectionCenterHz = 9.5e9;
        double lambdaDet = RfMath.SpeedOfLightMps / detectionCenterHz;
        CcmOutcome detCenter = baseDet with
        {
            Detection = baseDet.Detection with
            {
                Band = RfBand.X,
                CenterFrequencyHz = detectionCenterHz,
                DopplerHz = (2.0 * 300.0) / lambdaDet,
            },
        };
        TrackSlot[] detCenterTracks = new TrackSlot[2];
        TrackerAndFusion.Step(detCenterTracks, [detCenter], 0.0, default, default, 10.0e9, in cfg, ref nextId);
        Assert.Equal(-300.0, detCenterTracks[0].LastRangeRateMps, 6);

        // With no measured detection center, the sensor center wins over the W-band default.
        const double sensorCenterHz = 9.5e9;
        double lambdaSensor = RfMath.SpeedOfLightMps / sensorCenterHz;
        CcmOutcome sensorCenter = baseDet with
        {
            Detection = baseDet.Detection with
            {
                Band = RfBand.W,
                CenterFrequencyHz = 0.0,
                DopplerHz = (2.0 * 300.0) / lambdaSensor,
            },
        };
        TrackSlot[] sensorCenterTracks = new TrackSlot[2];
        TrackerAndFusion.Step(sensorCenterTracks, [sensorCenter], 0.0, default, default, sensorCenterHz, in cfg, ref nextId);
        Assert.Equal(-300.0, sensorCenterTracks[0].LastRangeRateMps, 6);

        // Invalid measured carrier is rejected instead of silently producing a biased radial velocity.
        CcmOutcome invalidCenter = baseDet with { Detection = baseDet.Detection with { CenterFrequencyHz = -1.0 } };
        TrackSlot[] invalidTracks = new TrackSlot[2];
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            TrackerAndFusion.Step(invalidTracks, [invalidCenter], 0.0, default, default, 10.0e9, in cfg, ref nextId));
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(49.05)] // 5 G lateral evasion
    public void EndToEndPhase3CPlus3DPlus2GInterceptsTargetFromTenHzNoisyRadar(double targetLateralAccelMps2)
    {
        SimDefSet assets = LoadGuidedAssets();
        var initial = new OrdnanceState(
            new Vec3d(0, 0, 5000),
            new Vec3d(250, 0, 0),
            new Quatd(0, 0, 0, 1),
            default,
            0.0);

        SimWorld world = SimWorld.CreateOrdnance(Dt, 1, 4, 8, assets, "ord.simdef", "air.simdef", in initial);

        var radarTx = new RfEmission
        {
            Emitter = EntityHandle.Create(1, 1),
            Band = RfBand.X,
            WaveformKind = RfWaveformKind.PulseDopplerMprf,
            Coherence = RfCoherenceMode.CoherentPulseDoppler,
            PrfRegime = RfPrfRegime.Mprf,
            AngleTracker = RfAngleTrackerKind.Monopulse,
            Steering = RfSteeringKind.Esa,
            CenterFrequencyHz = 10.0e9,
            BandwidthHz = 2.0e6,
            PrfHz = 15_000.0,
            PulseWidthS = 2e-6,
            DwellS = 0.005,
            PeakPowerW = 100_000.0,
            SystemLossLin = 1.5,
            Antenna = new RfAntennaPattern { MainlobeGainLin = 2000.0, HalfBeamwidthRad = 0.5, SidelobeGainLin = 2.0 },
        };
        var radarRx = new RfReceiverSpec
        {
            Role = RfReceiverRole.TwoWayRadar,
            Passband = RfBand.X,
            Coherence = RfCoherenceMode.CoherentPulseDoppler,
            AngleTracker = RfAngleTrackerKind.Monopulse,
            Steering = RfSteeringKind.Esa,
            Polarization = RfPolarization.Horizontal,
            CenterFrequencyHz = 10.0e9,
            BandwidthHz = 2.0e6,
            NoiseFigureLin = 2.5,
            MinDetectableSignalW = 1e-14,
            SystemLossLin = 1.5,
            Antenna = new RfAntennaPattern { MainlobeGainLin = 2000.0, HalfBeamwidthRad = 0.5, SidelobeGainLin = 2.0 },
        };
        var feCfg = new FrontEndConfig
        {
            FalseAlarmProbabilityPfa = 1e-6,
            CfarReferenceCellsHalfN = 8,
            NonCoherentIntegrationsN = 1,
            MlcNotchHalfWidthMps = 10.0,
            BlindSpeedHalfWidthMps = 10.0,
            MonopulseSlopeKm = 1.5,
            GlintFactor = 0.05,
            LookDownClutterSigma0Lin = 0.0,
        };
        var ccmCfg = new CcmConfig
        {
            SlbGuardRatioLin = 1.0,
            SlcNullDepthLin = 0.01,
            LeadingEdgeRangeGateM = 150.0,
            RangeRateConsistencyTolMps = 40.0,
            ConicalScanAmSensitivityRad = 0.15,
            CrossEyeAngleScaleRad = 0.1,
            CrossEyePhaseAnomalyTolRad = 0.35,
        };
        TrackerConfig trkCfg = MakeConfig(initM: 1, initN: 2);

        TrackSlot[] tracks = new TrackSlot[4];
        uint nextId = 1;
        uint trackId = 0;
        var rng = Xoroshiro128Plus.FromSeed(42);
        Span<RfDetection> dets = stackalloc RfDetection[2];
        Span<CcmOutcome> outs = stackalloc CcmOutcome[2];

        var tgtPos = new Vec3d(4500.0, 400.0, 5000.0);
        var tgtVel = new Vec3d(0.0, -120.0, 0.0);
        double minMiss = double.PositiveInfinity;

        for (int step = 0; step < 1200; step++)
        {
            double t = step * Dt;
            if (step % 12 == 0) // 10 Hz radar dwell
            {
                Vec3d radarPos = world.OrdnanceState.PositionM;
                Vec3d radarVel = world.OrdnanceState.VelocityMps;
                Vec3d bore = SimMath.SafeNormalize(new Vec3d(tgtPos.X - radarPos.X, tgtPos.Y - radarPos.Y, tgtPos.Z - radarPos.Z));
                var tgtDesc = new RfTargetDescriptor
                {
                    Target = EntityHandle.Create(2, 1),
                    PositionM = tgtPos,
                    VelocityMps = tgtVel,
                    BodyToWorld = new Quatd(0, 0, 0, 1),
                    Rcs = new RcsProfile { NoseRcsM2 = 5.0, BeamRcsM2 = 10.0, TailRcsM2 = 6.0 },
                    PhysicalLengthM = 12.0,
                    SwerlingCase = 1,
                };
                int nDet = FrontEndReceiver.EvaluateRadarTargets([tgtDesc], [], in radarTx, in radarRx, in feCfg, radarPos, radarVel, bore, 0.0, RfRadarMode.Stt, ref rng, dets);
                int nOut = CounterCountermeasureGate.Evaluate(dets[..nDet], in radarRx, in ccmCfg, 0.0, 0.0, outs);
                TrackerAndFusion.Step(tracks, outs[..nOut], t, radarPos, radarVel, 10.0e9, in trkCfg, ref nextId);
                if (trackId == 0 && tracks[0].State == TrackLifecycleState.Firm)
                {
                    trackId = tracks[0].TrackId;
                }
            }

            OrdnanceTrackEstimate est = TrackerAndFusion.QueryOrdnanceTrackEstimate(tracks, trackId, t, in trkCfg);
            if (est.Valid)
            {
                world.SetOrdnanceTrack(est);
            }

            Vec3d m0 = world.OrdnanceState.PositionM;
            Vec3d t0 = tgtPos;
            SimWorld.AdvanceSteps(ref world, default, 1, Dt);
            if (targetLateralAccelMps2 != 0.0)
            {
                double speed = Math.Sqrt((tgtVel.X * tgtVel.X) + (tgtVel.Y * tgtVel.Y));
                if (speed > 1.0)
                {
                    // Rotate target velocity laterally at constant speed (5 G coordinated turn)
                    double omega = targetLateralAccelMps2 / speed;
                    double dTheta = omega * Dt;
                    double cos = Math.Cos(dTheta);
                    double sin = Math.Sin(dTheta);
                    tgtVel = new Vec3d((tgtVel.X * cos) - (tgtVel.Y * sin), (tgtVel.X * sin) + (tgtVel.Y * cos), tgtVel.Z);
                }
            }

            tgtPos = new Vec3d(tgtPos.X + (tgtVel.X * Dt), tgtPos.Y + (tgtVel.Y * Dt), tgtPos.Z + (tgtVel.Z * Dt));
            Vec3d m1 = world.OrdnanceState.PositionM;
            Vec3d t1 = tgtPos;

            var d0 = new Vec3d(m0.X - t0.X, m0.Y - t0.Y, m0.Z - t0.Z);
            var dv = new Vec3d((m1.X - t1.X) - d0.X, (m1.Y - t1.Y) - d0.Y, (m1.Z - t1.Z) - d0.Z);
            double dv2 = (dv.X * dv.X) + (dv.Y * dv.Y) + (dv.Z * dv.Z);
            double sStar = dv2 > 1e-18 ? Math.Clamp(-((d0.X * dv.X) + (d0.Y * dv.Y) + (d0.Z * dv.Z)) / dv2, 0.0, 1.0) : 0.0;
            var cpaVec = new Vec3d(d0.X + (dv.X * sStar), d0.Y + (dv.Y * sStar), d0.Z + (dv.Z * sStar));
            double miss = Math.Sqrt((cpaVec.X * cpaVec.X) + (cpaVec.Y * cpaVec.Y) + (cpaVec.Z * cpaVec.Z));
            if (miss < minMiss)
            {
                minMiss = miss;
            }

            if (miss < 5.0 && step > 120)
            {
                break;
            }
        }

        double maxMiss = targetLateralAccelMps2 == 0.0 ? 5.0 : 10.0;
        Assert.True(minMiss < maxMiss, $"Expected closed-loop 10 Hz radar + 120 Hz guidance intercept < {maxMiss:F1} m, got {minMiss:F3} m.");
    }

    [Fact]
    public void RejectsInvalidInputsAndAllocatesZeroBytesInHotLoop()
    {
        TrackSlot[] tracks = new TrackSlot[4];
        TrackerConfig cfg = MakeConfig();
        uint nextId = 1;

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            TrackerAndFusion.Step(tracks, [], double.NaN, default, default, 10.0e9, in cfg, ref nextId));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            TrackerAndFusion.Step(tracks, [], 0.0, default, default, 0.0, in cfg, ref nextId));
        TrackerConfig badCfg = cfg with { GateGamma = -1.0 };
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            TrackerAndFusion.Step(tracks, [], 0.0, default, default, 10.0e9, in badCfg, ref nextId));

        CcmOutcome[] badOut = [new CcmOutcome { Accepted = true, Detection = new RfDetection { RangeM = double.NaN } }];
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            TrackerAndFusion.Step(tracks, badOut, 0.0, default, default, 10.0e9, in cfg, ref nextId));

        // Warm JIT
        CcmOutcome[] outs = [MakeAccepted3D(new Vec3d(10_000, 0, 5000), new Vec3d(-250, 0, 0), EntityHandle.Create(2, 1))];
        for (int i = 0; i < 8; i++)
        {
            TrackerAndFusion.Step(tracks, outs, i * 0.1, default, default, 10.0e9, in cfg, ref nextId);
            _ = TrackerAndFusion.QueryOrdnanceTrackEstimate(tracks, tracks[0].TrackId, (i * 0.1) + 0.05, in cfg);
        }

        int gen0Before = GC.CollectionCount(0);
        long allocBefore = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 8; i < 40; i++)
        {
            TrackerAndFusion.Step(tracks, outs, i * 0.1, default, default, 10.0e9, in cfg, ref nextId);
            _ = TrackerAndFusion.QueryOrdnanceTrackEstimate(tracks, tracks[0].TrackId, (i * 0.1) + 0.05, in cfg);
        }

        long allocBytes = GC.GetAllocatedBytesForCurrentThread() - allocBefore;
        int gen0Delta = GC.CollectionCount(0) - gen0Before;
        Assert.Equal(0L, allocBytes);
        Assert.Equal(0, gen0Delta);
    }

    private static SimDefSet LoadGuidedAssets()
    {
        string airYaml = Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "air.yaml");
        const string ordYaml = """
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
            motor:
              stages:
                - delay_s: 0.0
                  burn_time_s: 3.0
                  propellant_mass_kg: 27.0
                  sea_level_thrust_n: 12000.0
                  vacuum_thrust_n: 13500.0
            guidance:
              midcourse_hz: 25.0
              terminal_hz: 80.0
              pn_gain: 4.0
              apn_gain: 2.0
              cn_alpha_per_rad: 24.0
              cn_max: 10.0
              induced_drag_k: 0.03
              fin_cn_per_rad: 6.0
              fin_arm_m: 1.1
              fin_max_rad: 0.35
              fin_rate_radps: 8.0
              tvc_max_rad: 0.20
              tvc_rate_radps: 8.0
              tvc_arm_m: 1.3
              max_accel_mps2: 400.0
              max_aoa_rad: 0.45
              max_rate_radps: 6.0
              handoff_cone_rad: 1.0471975511965976
              rate_kp: 12.0
              aoa_kp: 5.0
            """;
        byte[] airBytes = ConfigBaker.Bake(File.ReadAllText(airYaml));
        byte[] ordBytes = ConfigBaker.Bake(ordYaml);
        var map = new Dictionary<string, ReadOnlyMemory<byte>>
        {
            ["air.simdef"] = airBytes,
            ["ord.simdef"] = ordBytes,
        };
        return SimDef.Load(map);
    }
}
