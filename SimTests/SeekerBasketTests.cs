using System;
using SimCore;
using SimCore.Contracts;
using Xunit;

namespace SimTests;

public sealed class SeekerBasketTests
{
    private static TrackerConfig Config => new()
    {
        InitM = 2,
        InitN = 3,
        CoastThresholdS = 0.25,
        DropThresholdS = 10.0,
        GateGamma = 16.0,
        DefaultAngleRangeM = 5000.0,
        AccelDecayTauS = 1.5,
        Imm = new ImmModelParams
        {
            CvProcessNoiseM2ps3 = 1.0,
            CaProcessNoiseM2ps5 = 0.01,
            TransitionCvToCv = 0.98,
            TransitionCaToCa = 0.98,
            InitialVelSigmaMps = 50.0,
            InitialAccelSigmaMps2 = 10.0,
        },
    };

    private static TrackSlot Track(uint id, Vec3d pos, Vec3d vel, double timeS, TrackLifecycleState state = TrackLifecycleState.Firm)
    {
        var trk = new TrackSlot
        {
            TrackId = id,
            State = state,
            ModeProbCv = 0.8,
            ModeProbCa = 0.2,
            LastUpdateTimeS = timeS,
            LastDetectionTimeS = timeS,
        };
        for (int i = 0; i < 9; i++)
        {
            trk.CvState.X[i] = 0.0;
            trk.CaState.X[i] = 0.0;
        }
        trk.CvState.X[0] = pos.X;
        trk.CvState.X[1] = pos.Y;
        trk.CvState.X[2] = pos.Z;
        trk.CvState.X[3] = vel.X;
        trk.CvState.X[4] = vel.Y;
        trk.CvState.X[5] = vel.Z;
        trk.CaState.X[0] = pos.X;
        trk.CaState.X[1] = pos.Y;
        trk.CaState.X[2] = pos.Z;
        trk.CaState.X[3] = vel.X;
        trk.CaState.X[4] = vel.Y;
        trk.CaState.X[5] = vel.Z;
        return trk;
    }

    [Fact]
    public void BasketSelectsClosestFirmTrackInsideAngleAndRangeAroundPropagatedCue()
    {
        TrackerConfig config = Config;
        Vec3d zeroVel = default;
        Vec3d sensorPos = default;
        TrackSlot[] tracks =
        [
            Track(1, new Vec3d(1000, 260, 0), zeroVel, 2.0),
            Track(2, new Vec3d(1000, 80, 0), zeroVel, 2.0),
            Track(3, new Vec3d(1000, 100, 0), zeroVel, 2.0, TrackLifecycleState.Tentative),
            Track(4, new Vec3d(1000, 500, 0), zeroVel, 2.0),
            Track(5, new Vec3d(2000, 100, 0), zeroVel, 2.0),
        ];
        // Cue at t=1 is (1000, 0, 0), propagating +100 m/s in Y: at t=2 cue is (1000, 100, 0).
        var basket = new SeekerAcquisitionBasket(new Vec3d(1000, 0, 0), new Vec3d(0, 100, 0), 2000.0, 0.2, 1.0);
        // Track 2 (~0.02 rad) is closer to the cue LOS than track 1 (~0.159 rad); track 3 is
        // Tentative, track 4 is outside the 0.2 rad cone, track 5 is outside the 2000 m range.
        Assert.Equal(2u, TrackerAndFusion.SelectBasketTrack(tracks, 2.0, sensorPos, in basket, in config));

        // A 0.01 rad cone excludes track 2 (about 0.02 rad); with only track 1 present a 0.18 rad
        // cone accepts it (about 0.159 rad).
        var narrow = basket with { MaxAngleRad = 0.01 };
        Assert.Equal(0u, TrackerAndFusion.SelectBasketTrack(tracks, 2.0, sensorPos, in narrow, in config));
        TrackSlot[] firstOnly = [tracks[0]];
        var medium = basket with { MaxAngleRad = 0.18 };
        Assert.Equal(1u, TrackerAndFusion.SelectBasketTrack(firstOnly, 2.0, sensorPos, in medium, in config));

        // Cue-time propagation: at t=1 the cue is at Y=0; a track at Y=195 is outside a 0.1 rad
        // cone (0.192 rad), but at t=2 the cue has moved to Y=100 so the same track is at 0.095 rad.
        TrackSlot[] one = [Track(7, new Vec3d(1000, 195, 0), zeroVel, 1.0)];
        var moving = new SeekerAcquisitionBasket(new Vec3d(1000, 0, 0), new Vec3d(0, 100, 0), 2000.0, 0.1, 1.0);
        Assert.Equal(0u, TrackerAndFusion.SelectBasketTrack(one, 1.0, sensorPos, in moving, in config));
        Assert.Equal(7u, TrackerAndFusion.SelectBasketTrack(one, 2.0, sensorPos, in moving, in config));

        // Range gate: exactly at MaxRangeM passes; beyond fails.
        TrackSlot[] edge = [Track(8, new Vec3d(1500, 0, 0), zeroVel, 1.0)];
        var rangeBasket = new SeekerAcquisitionBasket(new Vec3d(1500, 0, 0), zeroVel, 1500.0, 0.1, 1.0);
        Assert.Equal(8u, TrackerAndFusion.SelectBasketTrack(edge, 1.0, sensorPos, in rangeBasket, in config));
        var tooShort = rangeBasket with { MaxRangeM = 1499.0 };
        Assert.Equal(0u, TrackerAndFusion.SelectBasketTrack(edge, 1.0, sensorPos, in tooShort, in config));

        // Exact angle ties choose the lowest track index.
        TrackSlot[] tied =
        [
            Track(11, new Vec3d(1000, 50, 0), zeroVel, 1.0),
            Track(12, new Vec3d(1000, 50, 0), zeroVel, 1.0),
        ];
        Assert.Equal(11u, TrackerAndFusion.SelectBasketTrack(tied, 1.0, sensorPos, in moving, in config));

        // Coasting tracks remain eligible using the same extrapolation/drop checks; Dropped and
        // Tentative tracks do not.
        TrackSlot[] coasting =
        [
            Track(13, new Vec3d(1000, 100, 0), zeroVel, 2.0, TrackLifecycleState.Coasting),
            Track(14, new Vec3d(1000, 100, 0), zeroVel, 2.0, TrackLifecycleState.Dropped),
        ];
        Assert.Equal(13u, TrackerAndFusion.SelectBasketTrack(coasting, 2.0, sensorPos, in basket, in config));
        TrackSlot[] tentativeOnly = [Track(15, new Vec3d(1000, 100, 0), zeroVel, 2.0, TrackLifecycleState.Tentative)];
        Assert.Equal(0u, TrackerAndFusion.SelectBasketTrack(tentativeOnly, 2.0, sensorPos, in basket, in config));

        // Invalid basket geometry or query before cue time is rejected.
        var badRange = moving with { MaxRangeM = 0.0 };
        Assert.Throws<ArgumentOutOfRangeException>(() => TrackerAndFusion.SelectBasketTrack(one, 1.0, sensorPos, in badRange, in config));
        var badAngle = moving with { MaxAngleRad = 0.0 };
        Assert.Throws<ArgumentOutOfRangeException>(() => TrackerAndFusion.SelectBasketTrack(one, 1.0, sensorPos, in badAngle, in config));
        Assert.Throws<ArgumentOutOfRangeException>(() => TrackerAndFusion.SelectBasketTrack(one, 0.5, sensorPos, in moving, in config));
    }
}
