using System;
using SimCore;
using SimCore.Contracts;
using Xunit;

namespace SimTests;

public sealed class Phase4D2BearingTriangulationTests
{
    private static void AssertCov4Spd(in CovMatrix4 p)
    {
        for (int k = 0; k < 16; k++)
        {
            Assert.True(double.IsFinite(p[k]), "CovMatrix4 entry must be finite.");
        }

        for (int r = 0; r < 4; r++)
        {
            Assert.True(p[(r * 4) + r] > 0.0, "CovMatrix4 diagonal must be strictly positive.");
            for (int c = r + 1; c < 4; c++)
            {
                Assert.True(Math.Abs(p[(r * 4) + c] - p[(c * 4) + r]) <= 1e-10 * (1.0 + Math.Abs(p[(r * 4) + c])));
            }
        }

        Span<double> l = stackalloc double[16];
        for (int i = 0; i < 4; i++)
        {
            for (int j = 0; j <= i; j++)
            {
                double sum = p[(i * 4) + j];
                for (int k = 0; k < j; k++)
                {
                    sum -= l[(i * 4) + k] * l[(j * 4) + k];
                }

                if (i == j)
                {
                    Assert.True(sum > 0.0 && double.IsFinite(sum), "CovMatrix4 must be strictly SPD.");
                    l[(i * 4) + i] = Math.Sqrt(sum);
                }
                else
                {
                    l[(i * 4) + j] = sum / l[(j * 4) + j];
                }
            }
        }
    }

    private static void AssertCov9Spd(in CovMatrix9 p)
    {
        for (int k = 0; k < 81; k++)
        {
            Assert.True(double.IsFinite(p[k]), "CovMatrix9 entry must be finite.");
        }

        for (int r = 0; r < 9; r++)
        {
            for (int c = r + 1; c < 9; c++)
            {
                Assert.True(Math.Abs(p[(r * 9) + c] - p[(c * 9) + r]) <= 1e-8 * (1.0 + Math.Abs(p[(r * 9) + c])));
            }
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
                    Assert.True(sum > 0.0 && double.IsFinite(sum), "CovMatrix9 must be strictly SPD.");
                    l[(i * 9) + i] = Math.Sqrt(sum);
                }
                else
                {
                    l[(i * 9) + j] = sum / l[(j * 9) + j];
                }
            }
        }
    }

    private static BearingStrobeObservation MakeStrobe(
        uint shipId,
        Vec3d shipPosM,
        Vec3d targetPosM,
        SensorDomain domain,
        uint bandMask,
        double azSigmaRad,
        double elSigmaRad,
        bool hasElevation,
        double timestampS,
        bool supportsPassiveRanging = false,
        double freqHz = 0.0,
        double freqSigmaHz = 0.0,
        double priS = 0.0,
        Vec3d shipVelMps = default,
        bool hasRate = false,
        Vec3d targetVelMps = default)
    {
        Vec3d rel = new(targetPosM.X - shipPosM.X, targetPosM.Y - shipPosM.Y, targetPosM.Z - shipPosM.Z);
        double horizSq = (rel.X * rel.X) + (rel.Y * rel.Y);
        double horiz = Math.Sqrt(horizSq);
        double rangeSq = horizSq + (rel.Z * rel.Z);
        double range = Math.Sqrt(rangeSq);
        double az = Math.Atan2(rel.Y, rel.X);
        double el = hasElevation ? Math.Atan2(rel.Z, horiz) : 0.0;
        double azRate = 0.0;
        double elRate = 0.0;
        if (hasRate)
        {
            Vec3d vRel = new(targetVelMps.X - shipVelMps.X, targetVelMps.Y - shipVelMps.Y, targetVelMps.Z - shipVelMps.Z);
            azRate = ((rel.X * vRel.Y) - (rel.Y * vRel.X)) / Math.Max(1e-6, horizSq);
            double cosAz = Math.Cos(az);
            double sinAz = Math.Sin(az);
            double sinEl = Math.Sin(el);
            double cosEl = Math.Cos(el);
            elRate = hasElevation
                ? (((-sinEl * cosAz * vRel.X) + (-sinEl * sinAz * vRel.Y) + (cosEl * vRel.Z)) / Math.Max(1e-6, range))
                : 0.0;
        }

        return new BearingStrobeObservation
        {
            ShipId = shipId,
            ShipPosM = shipPosM,
            ShipVelMps = shipVelMps,
            AzRad = az,
            ElRad = el,
            AzSigmaRad = azSigmaRad,
            ElSigmaRad = hasElevation ? elSigmaRad : 0.0,
            Mask = hasElevation ? (MeasurementMask.Azimuth | MeasurementMask.Elevation) : MeasurementMask.Azimuth,
            Domain = domain,
            BandMask = bandMask,
            FrequencyHz = freqHz,
            FrequencySigmaHz = freqSigmaHz,
            PriS = priS,
            HasAngularRate = hasRate,
            AzRateRadps = azRate,
            ElRateRadps = elRate,
            TimestampS = timestampS,
            TimestampTick = (uint)Math.Round(timestampS * 100.0),
            SupportsOwnShipPassiveRanging = supportsPassiveRanging,
        };
    }

    private static CovMatrix9 DiagCov9(double posVar, double velVar, double accVar)
    {
        CovMatrix9 p = default;
        for (int a = 0; a < 3; a++)
        {
            p[(a * 9) + a] = posVar;
            p[((3 + a) * 9) + (3 + a)] = velVar;
            p[((6 + a) * 9) + (6 + a)] = accVar;
        }

        return p;
    }

    [Fact]
    public void BearingPoolKeepsSingleShipIrstAndRwrIsolatedWithZeroRangeAndSpdCovariance()
    {
        var pool = new BearingTrackPool(8);
        Vec3d target = new(30_000.0, 5_000.0, 6_000.0);
        BearingStrobeObservation irstObs = MakeStrobe(1, new Vec3d(0, 0, 5000), target, SensorDomain.Irst, 0x0C, 0.0005, 0.0005, true, 1.0);
        irstObs.Mask |= MeasurementMask.Range; // Range bit must be ignored by BearingTrackPool.Update.

        int irstIdx = pool.Update(in irstObs, 100U);
        Assert.True(irstIdx >= 0);
        BearingTrack irstTrk = pool.AsSpan()[irstIdx];
        Assert.False(irstTrk.HasValidRange);
        Assert.False(irstTrk.Promoted);
        Assert.Equal(0.0, irstTrk.RangeM);
        Assert.Equal(0.0, irstTrk.RangeSigmaM);
        Assert.Equal(MeasurementMask.Azimuth | MeasurementMask.Elevation, irstTrk.MeasurementMask);
        AssertCov4Spd(in irstTrk.Covariance);

        BearingStrobeObservation rwrObs = MakeStrobe(
            1, new Vec3d(0, 0, 5000), new Vec3d(0, 25_000, 5000), SensorDomain.Rwr, 0x10, 0.08, 0.0, false, 1.0,
            freqHz: 9.5e9, freqSigmaHz: 5e6, priS: 0.001);
        int rwrIdx = pool.Update(in rwrObs, 100U);
        Assert.True(rwrIdx >= 0 && rwrIdx != irstIdx);
        BearingTrack rwrTrk = pool.AsSpan()[rwrIdx];
        Assert.False(rwrTrk.HasValidRange);
        Assert.Equal(0.0, rwrTrk.RangeM);
        Assert.Equal(0.0, rwrTrk.ThetaRad);
        Assert.Equal(MeasurementMask.Azimuth, rwrTrk.MeasurementMask);
        AssertCov4Spd(in rwrTrk.Covariance);

        // Repeated updates contract angular uncertainty without ever collapsing into a range estimate.
        double priorAzVar = pool.AsSpan()[irstIdx].Covariance[0];
        for (int step = 2; step <= 6; step++)
        {
            BearingStrobeObservation next = MakeStrobe(1, new Vec3d(0, 0, 5000), target, SensorDomain.Irst, 0x0C, 0.0005, 0.0005, true, step * 0.5);
            Assert.Equal(irstIdx, pool.Update(in next, (uint)(100 + step)));
        }

        BearingTrack updated = pool.AsSpan()[irstIdx];
        Assert.False(updated.HasValidRange);
        Assert.Equal(0.0, updated.RangeM);
        Assert.True(updated.Covariance[0] < priorAzVar);
        AssertCov4Spd(in updated.Covariance);
    }

    [Fact]
    public void ActiveRangePromotionCreatesSpdTrack3DAndRejectsInvalidInputs()
    {
        var pool = new BearingTrackPool(8);
        Vec3d target = new(20_000.0, 0.0, 5_000.0);
        BearingStrobeObservation obs = MakeStrobe(1, new Vec3d(0, 0, 5000), target, SensorDomain.Irst, 0x0C, 0.0005, 0.0005, true, 1.0);
        int idx = pool.Update(in obs, 100U);

        Assert.Throws<ArgumentOutOfRangeException>(() => pool.TryPromoteWithActiveRange(idx, 0.0, 10.0, 1.0, 100U, 10U, out _));
        Assert.Throws<ArgumentOutOfRangeException>(() => pool.TryPromoteWithActiveRange(idx, -50.0, 10.0, 1.0, 100U, 10U, out _));
        Assert.Throws<ArgumentOutOfRangeException>(() => pool.TryPromoteWithActiveRange(idx, 20_000.0, double.NaN, 1.0, 100U, 10U, out _));

        Assert.True(pool.TryPromoteWithActiveRange(idx, 20_000.0, 25.0, 1.0, 100U, 77U, out Track3D promoted));
        Assert.True(promoted.Valid);
        Assert.True(promoted.HasValidRange);
        Assert.Equal(TrackConfidence.Nominal, promoted.Confidence);
        Assert.Equal(77U, promoted.TrackId);
        Assert.True(Math.Abs(promoted.PositionM.X - 20_000.0) < 1e-6);
        Assert.True(Math.Abs(promoted.PositionM.Y) < 1e-6);
        Assert.True(Math.Abs(promoted.PositionM.Z - 5_000.0) < 1e-6);
        AssertCov9Spd(in promoted.Covariance);

        // Already promoted track cannot be promoted twice.
        Assert.False(pool.TryPromoteWithActiveRange(idx, 20_000.0, 25.0, 1.5, 150U, 78U, out _));
        Assert.True(pool.AsSpan()[idx].Promoted);
        Assert.True(pool.AsSpan()[idx].HasValidRange);
        Assert.Equal(20_000.0, pool.AsSpan()[idx].RangeM);
    }

    [Fact]
    public void OwnShipPassiveRangingRequiresOptInFlagAnd1500mCrossRangeBaseline()
    {
        Vec3d target = new(0.0, 20_000.0, 5_000.0);

        // Disabled by default even with a 3000 m cross-range maneuver.
        var disabledPool = new BearingTrackPool(8);
        int idxOff = disabledPool.Update(MakeStrobe(1, new Vec3d(-1500, 0, 5000), target, SensorDomain.Irst, 0x0C, 0.0005, 0.0005, true, 0.0, supportsPassiveRanging: false), 0U);
        disabledPool.Update(MakeStrobe(1, new Vec3d(0, 0, 5000), target, SensorDomain.Irst, 0x0C, 0.0005, 0.0005, true, 1.0, supportsPassiveRanging: false), 10U);
        disabledPool.Update(MakeStrobe(1, new Vec3d(1500, 0, 5000), target, SensorDomain.Irst, 0x0C, 0.0005, 0.0005, true, 2.0, supportsPassiveRanging: false), 20U);
        Assert.True(disabledPool.AsSpan()[idxOff].DeltaSPerpM >= 1500.0);
        Assert.False(disabledPool.TryPromoteOwnShipPassive(idxOff, 20U, 5U, out _));

        // Enabled but baseline < 1500 m must still fail.
        var shortPool = new BearingTrackPool(8);
        int idxShort = shortPool.Update(MakeStrobe(1, new Vec3d(0, 0, 5000), target, SensorDomain.Irst, 0x0C, 0.0005, 0.0005, true, 0.0, supportsPassiveRanging: true), 0U);
        shortPool.Update(MakeStrobe(1, new Vec3d(400, 0, 5000), target, SensorDomain.Irst, 0x0C, 0.0005, 0.0005, true, 1.0, supportsPassiveRanging: true), 10U);
        shortPool.Update(MakeStrobe(1, new Vec3d(900, 0, 5000), target, SensorDomain.Irst, 0x0C, 0.0005, 0.0005, true, 2.0, supportsPassiveRanging: true), 20U);
        Assert.True(shortPool.AsSpan()[idxShort].DeltaSPerpM < 1500.0);
        Assert.False(shortPool.TryPromoteOwnShipPassive(idxShort, 20U, 6U, out _));

        // Enabled + DeltaSPerp >= 1500 m + monotonic bearing progression promotes cleanly.
        var okPool = new BearingTrackPool(8);
        int idxOk = okPool.Update(MakeStrobe(1, new Vec3d(-1500, 0, 5000), target, SensorDomain.Irst, 0x0C, 0.0002, 0.0002, true, 0.0, supportsPassiveRanging: true), 0U);
        okPool.Update(MakeStrobe(1, new Vec3d(-500, 0, 5000), target, SensorDomain.Irst, 0x0C, 0.0002, 0.0002, true, 1.0, supportsPassiveRanging: true), 10U);
        okPool.Update(MakeStrobe(1, new Vec3d(500, 0, 5000), target, SensorDomain.Irst, 0x0C, 0.0002, 0.0002, true, 2.0, supportsPassiveRanging: true), 20U);
        okPool.Update(MakeStrobe(1, new Vec3d(1500, 0, 5000), target, SensorDomain.Irst, 0x0C, 0.0002, 0.0002, true, 3.0, supportsPassiveRanging: true), 30U);
        Assert.True(okPool.AsSpan()[idxOk].DeltaSPerpM >= 1500.0);
        Assert.True(okPool.TryPromoteOwnShipPassive(idxOk, 30U, 9U, out Track3D passiveTrack));
        Assert.True(passiveTrack.Valid);
        Assert.True(passiveTrack.HasValidRange);
        Assert.Equal(TrackConfidence.Nominal, passiveTrack.Confidence);
        Assert.True(Math.Abs(passiveTrack.PositionM.Y - 20_000.0) < 2000.0);
        AssertCov9Spd(in passiveTrack.Covariance);
    }

    [Fact]
    public void DatalinkPromotionGateAcceptsWithinChi2LimitAndRejectsOutsideOrAmbiguous()
    {
        var pool = new BearingTrackPool(8);
        Vec3d target = new(30_000.0, 0.0, 5_000.0);
        int idx = pool.Update(MakeStrobe(1, new Vec3d(0, 0, 5000), target, SensorDomain.Irst, 0x0C, 0.001, 0.001, true, 2.0), 200U);

        DatalinkTrackPacket outside = new()
        {
            Kind = DatalinkKind.Link16,
            SenderRole = DatalinkNodeRole.Fighter,
            TimestampTick = 200U,
            TimestampS = 2.0,
            PositionM = new Vec3d(30_000.0, 500.0, 5_000.0), // ~16.7 mrad off -> d^2 >> 9.21
            VelocityMps = new Vec3d(0.0, 0.0, 0.0),
            Covariance = DiagCov9(400.0, 25.0, 4.0),
            ContributorMask = 0b10UL,
            HasValidRange = true,
            HasAcceleration = true,
            Confidence = TrackConfidence.Nominal,
            TrackId = 12U,
        };
        Assert.False(pool.TryPromoteFromDatalink(idx, in outside, 12U, out _));

        DatalinkTrackPacket legacyKind = outside with { Kind = DatalinkKind.VoiceGciWw2, PositionM = target };
        Assert.False(pool.TryPromoteFromDatalink(idx, in legacyKind, 12U, out _));

        DatalinkTrackPacket ghost = outside with { Confidence = TrackConfidence.TentativeGhostAmbiguous, PositionM = target };
        Assert.False(pool.TryPromoteFromDatalink(idx, in ghost, 12U, out _));

        DatalinkTrackPacket aligned = outside with { PositionM = new Vec3d(30_000.0, 30.0, 5_000.0) }; // 1 mrad -> d^2 ~ 1 <= 9.21
        Assert.True(pool.TryPromoteFromDatalink(idx, in aligned, 15U, out Track3D promoted));
        Assert.True(promoted.Valid);
        Assert.True(promoted.HasValidRange);
        Assert.Equal(SensorDomain.Datalink, promoted.SourceDomain);
        Assert.Equal(TrackConfidence.Nominal, promoted.Confidence);
        Assert.Equal(15U, promoted.TrackId);
        Assert.True(pool.AsSpan()[idx].Promoted);
    }

    [Fact]
    public void TwoShipCoplanarTwoTargetGridPreservesGhostAmbiguityAndThirdShipBreaksIt()
    {
        Vec3d shipA = new(-10_000.0, 0.0, 5_000.0);
        Vec3d shipB = new(10_000.0, 0.0, 5_000.0);
        Vec3d shipC = new(0.0, -5_000.0, 5_000.0);

        Vec3d t1 = new(-5_000.0, 20_000.0, 5_000.0);
        Vec3d t2 = new(5_000.0, 25_000.0, 5_000.0);

        BearingStrobeObservation[] twoShipStrobes =
        [
            MakeStrobe(1, shipA, t1, SensorDomain.Irst, 0x0C, 0.0005, 0.0005, true, 1.0),
            MakeStrobe(1, shipA, t2, SensorDomain.Irst, 0x0C, 0.0005, 0.0005, true, 1.0),
            MakeStrobe(2, shipB, t1, SensorDomain.Irst, 0x0C, 0.0005, 0.0005, true, 1.0),
            MakeStrobe(2, shipB, t2, SensorDomain.Irst, 0x0C, 0.0005, 0.0005, true, 1.0),
        ];

        var candidates = new TriangulationCandidate[32];
        int twoShipCount = TriangulationKernel.TriangulateStrobes(twoShipStrobes, candidates);
        Assert.Equal(4, twoShipCount);
        for (int i = 0; i < twoShipCount; i++)
        {
            Assert.Equal(TrackConfidence.TentativeGhostAmbiguous, candidates[i].Confidence);
            Assert.True(TriangulationKernel.TryPromoteCandidate(in candidates[i], (uint)(i + 1), out Track3D ghostTrack));
            Assert.Equal(TrackConfidence.TentativeGhostAmbiguous, ghostTrack.Confidence);
        }

        // Adding a 3rd ship breaks the 2x2 ghost grid and deduplicates to exactly 2 Nominal true targets.
        BearingStrobeObservation[] threeShipStrobes =
        [
            twoShipStrobes[0],
            twoShipStrobes[1],
            twoShipStrobes[2],
            twoShipStrobes[3],
            MakeStrobe(3, shipC, t1, SensorDomain.Irst, 0x0C, 0.0005, 0.0005, true, 1.0),
            MakeStrobe(3, shipC, t2, SensorDomain.Irst, 0x0C, 0.0005, 0.0005, true, 1.0),
        ];

        int threeShipCount = TriangulationKernel.TriangulateStrobes(threeShipStrobes, candidates);
        Assert.Equal(2, threeShipCount);
        bool sawT1 = false;
        bool sawT2 = false;
        for (int i = 0; i < threeShipCount; i++)
        {
            Assert.Equal(TrackConfidence.Nominal, candidates[i].Confidence);
            Assert.True(candidates[i].SupportingShips >= 3);
            double d1 = Math.Sqrt(Math.Pow(candidates[i].PositionM.X - t1.X, 2) + Math.Pow(candidates[i].PositionM.Y - t1.Y, 2));
            double d2 = Math.Sqrt(Math.Pow(candidates[i].PositionM.X - t2.X, 2) + Math.Pow(candidates[i].PositionM.Y - t2.Y, 2));
            if (d1 < 50.0)
            {
                sawT1 = true;
            }

            if (d2 < 50.0)
            {
                sawT2 = true;
            }
        }

        Assert.True(sawT1 && sawT2);
    }

    [Fact]
    public void TwoShipAngularRatesResolveUniquePhysicalTargetsAndRejectSuperHyperSpeedGhosts()
    {
        Vec3d shipA = new(-10_000.0, 0.0, 5_000.0);
        Vec3d shipB = new(10_000.0, 0.0, 5_000.0);
        Vec3d t1 = new(-5_000.0, 20_000.0, 5_000.0);
        Vec3d t2 = new(5_000.0, 25_000.0, 5_000.0);

        // Distinct vertical rates break coplanar cross-paired ghost consistency cleanly.
        Vec3d v1 = new(0.0, 0.0, 300.0);
        Vec3d v2 = new(0.0, 0.0, -300.0);

        BearingStrobeObservation[] strobes =
        [
            MakeStrobe(1, shipA, t1, SensorDomain.Irst, 0x0C, 0.0005, 0.0005, true, 1.0, hasRate: true, targetVelMps: v1),
            MakeStrobe(1, shipA, t2, SensorDomain.Irst, 0x0C, 0.0005, 0.0005, true, 1.0, hasRate: true, targetVelMps: v2),
            MakeStrobe(2, shipB, t1, SensorDomain.Irst, 0x0C, 0.0005, 0.0005, true, 1.0, hasRate: true, targetVelMps: v1),
            MakeStrobe(2, shipB, t2, SensorDomain.Irst, 0x0C, 0.0005, 0.0005, true, 1.0, hasRate: true, targetVelMps: v2),
        ];

        var candidates = new TriangulationCandidate[32];
        int count = TriangulationKernel.TriangulateStrobes(strobes, candidates);
        Assert.Equal(2, count);
        for (int i = 0; i < count; i++)
        {
            Assert.Equal(TrackConfidence.Nominal, candidates[i].Confidence);
            Assert.True(candidates[i].HasVelocity);
            Assert.True(candidates[i].SpeedMps <= TriangulationKernel.MaxSpeedMps);
        }

        // Reject any single-target candidate requiring |v| > 1200 m/s.
        BearingStrobeObservation[] fastStrobes =
        [
            MakeStrobe(1, shipA, t1, SensorDomain.Irst, 0x0C, 0.0005, 0.0005, true, 1.0, hasRate: true, targetVelMps: new Vec3d(1600.0, 0.0, 0.0)),
            MakeStrobe(2, shipB, t1, SensorDomain.Irst, 0x0C, 0.0005, 0.0005, true, 1.0, hasRate: true, targetVelMps: new Vec3d(1600.0, 0.0, 0.0)),
        ];
        int fastCount = TriangulationKernel.TriangulateStrobes(fastStrobes, candidates);
        Assert.Equal(0, fastCount);
    }

    [Fact]
    public void TriangulationRejectsCrossingAngleGdopSkewAndSignatureMismatches()
    {
        var candidates = new TriangulationCandidate[16];
        Vec3d shipA = new(-1_000.0, 0.0, 5_000.0);
        Vec3d shipB = new(1_000.0, 0.0, 5_000.0);

        // 1. Crossing angle < 5 deg.
        Vec3d farTarget = new(0.0, 100_000.0, 5_000.0);
        BearingStrobeObservation[] narrow =
        [
            MakeStrobe(1, shipA, farTarget, SensorDomain.Irst, 0x0C, 0.0002, 0.0002, true, 1.0),
            MakeStrobe(2, shipB, farTarget, SensorDomain.Irst, 0x0C, 0.0002, 0.0002, true, 1.0),
        ];
        Assert.Equal(0, TriangulationKernel.TriangulateStrobes(narrow, candidates));

        // 2. GDOP > 0.25 * min(R_A, R_B).
        Vec3d midTarget = new(0.0, 10_000.0, 5_000.0);
        BearingStrobeObservation[] noisy =
        [
            MakeStrobe(1, new Vec3d(-5_000, 0, 5000), midTarget, SensorDomain.Irst, 0x0C, 0.25, 0.25, true, 1.0),
            MakeStrobe(2, new Vec3d(5_000, 0, 5000), midTarget, SensorDomain.Irst, 0x0C, 0.25, 0.25, true, 1.0),
        ];
        Assert.Equal(0, TriangulationKernel.TriangulateStrobes(noisy, candidates));

        // 3. Large epipolar skew (chi2_perp > 6.63).
        BearingStrobeObservation[] skewed =
        [
            MakeStrobe(1, new Vec3d(-10_000, 0, 5000), new Vec3d(0, 20_000, 5000), SensorDomain.Irst, 0x0C, 0.0002, 0.0002, true, 1.0),
            MakeStrobe(2, new Vec3d(10_000, 0, 5000), new Vec3d(0, 20_000, 6000), SensorDomain.Irst, 0x0C, 0.0002, 0.0002, true, 1.0),
        ];
        Assert.Equal(0, TriangulationKernel.TriangulateStrobes(skewed, candidates));

        // 4. Incompatible RWR frequency / PRI.
        BearingStrobeObservation[] badFreq =
        [
            MakeStrobe(1, new Vec3d(-10_000, 0, 5000), new Vec3d(0, 20_000, 5000), SensorDomain.Rwr, 0x10, 0.01, 0.0, false, 1.0, freqHz: 9.0e9, freqSigmaHz: 1e6, priS: 0.001),
            MakeStrobe(2, new Vec3d(10_000, 0, 5000), new Vec3d(0, 20_000, 5000), SensorDomain.Rwr, 0x10, 0.01, 0.0, false, 1.0, freqHz: 9.5e9, freqSigmaHz: 1e6, priS: 0.001),
        ];
        Assert.Equal(0, TriangulationKernel.TriangulateStrobes(badFreq, candidates));

        BearingStrobeObservation[] badPri =
        [
            MakeStrobe(1, new Vec3d(-10_000, 0, 5000), new Vec3d(0, 20_000, 5000), SensorDomain.Rwr, 0x10, 0.01, 0.0, false, 1.0, freqHz: 9.0e9, freqSigmaHz: 1e6, priS: 0.001),
            MakeStrobe(2, new Vec3d(10_000, 0, 5000), new Vec3d(0, 20_000, 5000), SensorDomain.Rwr, 0x10, 0.01, 0.0, false, 1.0, freqHz: 9.0e9, freqSigmaHz: 1e6, priS: 0.002),
        ];
        Assert.Equal(0, TriangulationKernel.TriangulateStrobes(badPri, candidates));

        // 5. Mismatched IRST band masks.
        BearingStrobeObservation[] badBand =
        [
            MakeStrobe(1, new Vec3d(-10_000, 0, 5000), new Vec3d(0, 20_000, 5000), SensorDomain.Irst, 0x04, 0.0005, 0.0005, true, 1.0),
            MakeStrobe(2, new Vec3d(10_000, 0, 5000), new Vec3d(0, 20_000, 5000), SensorDomain.Irst, 0x10, 0.0005, 0.0005, true, 1.0),
        ];
        Assert.Equal(0, TriangulationKernel.TriangulateStrobes(badBand, candidates));
    }

    [Fact]
    public void TriangulationAndBearingPoolWarmPathsAllocateZeroBytes()
    {
        var pool = new BearingTrackPool(16);
        Vec3d shipA = new(-10_000.0, 0.0, 5_000.0);
        Vec3d shipB = new(10_000.0, 0.0, 5_000.0);
        Vec3d target = new(0.0, 20_000.0, 5_000.0);
        BearingStrobeObservation[] strobes =
        [
            MakeStrobe(1, shipA, target, SensorDomain.Irst, 0x0C, 0.0005, 0.0005, true, 1.0),
            MakeStrobe(2, shipB, target, SensorDomain.Irst, 0x0C, 0.0005, 0.0005, true, 1.0),
        ];
        var candidates = new TriangulationCandidate[8];

        for (int i = 0; i < 64; i++)
        {
            pool.Update(in strobes[0], (uint)i);
            TriangulationKernel.TriangulateStrobes(strobes, candidates);
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        int totalCandidates = 0;
        for (int i = 0; i < 1000; i++)
        {
            pool.Update(in strobes[0], (uint)(100 + i));
            totalCandidates += TriangulationKernel.TriangulateStrobes(strobes, candidates);
        }

        long delta = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(1000, totalCandidates);
        Assert.Equal(0L, delta);
    }

    [Fact]
    public void PromotedBearingTrackReusesSlotAcrossRepeatedUpdatesWithoutExhaustingPool()
    {
        var pool = new BearingTrackPool(4);
        Vec3d observer = new(0.0, 0.0, 5_000.0);
        Vec3d target = new(20_000.0, 0.0, 5_000.0);
        int idx = pool.Update(MakeStrobe(1, observer, target, SensorDomain.Irst, 0x0C, 0.0005, 0.0005, true, 1.0), 100U);
        Assert.True(idx >= 0);
        Assert.True(pool.TryPromoteWithActiveRange(idx, 20_000.0, 25.0, 1.0, 100U, 55U, out _));

        double initialPsi = pool.AsSpan()[idx].PsiRad;
        for (int step = 1; step <= 30; step++)
        {
            double y = step * 10.0;
            BearingStrobeObservation next = MakeStrobe(
                1, observer, new Vec3d(20_000.0, y, 5_000.0), SensorDomain.Irst, 0x0C, 0.0005, 0.0005, true, 1.0 + (step * 0.1));
            int updatedIdx = pool.Update(in next, (uint)(100 + step));
            Assert.Equal(idx, updatedIdx);
        }

        Assert.Equal(1, pool.ActiveCount);
        BearingTrack finalTrack = pool.AsSpan()[idx];
        Assert.True(finalTrack.Promoted);
        Assert.True(finalTrack.HasValidRange);
        Assert.Equal(20_000.0, finalTrack.RangeM);
        Assert.Equal(25.0, finalTrack.RangeSigmaM);
        Assert.True(finalTrack.PsiRad > initialPsi);
        AssertCov4Spd(in finalTrack.Covariance);
    }

    [Fact]
    public void TryPromoteFromTriangulationPromotesBearingTrackPreservesGhostConfidenceAndRejectsInvalidCalls()
    {
        Vec3d shipA = new(-10_000.0, 0.0, 5_000.0);
        Vec3d shipB = new(10_000.0, 0.0, 5_000.0);
        Vec3d target = new(0.0, 20_000.0, 5_000.0);
        Vec3d target2 = new(5_000.0, 25_000.0, 5_000.0);

        BearingStrobeObservation[] strobes =
        [
            MakeStrobe(1, shipA, target, SensorDomain.Irst, 0x0C, 0.0005, 0.0005, true, 1.0),
            MakeStrobe(1, shipA, target2, SensorDomain.Irst, 0x0C, 0.0005, 0.0005, true, 1.0),
            MakeStrobe(2, shipB, target, SensorDomain.Irst, 0x0C, 0.0005, 0.0005, true, 1.0),
            MakeStrobe(2, shipB, target2, SensorDomain.Irst, 0x0C, 0.0005, 0.0005, true, 1.0),
        ];
        var candidates = new TriangulationCandidate[8];
        int count = TriangulationKernel.TriangulateStrobes(strobes, candidates);
        Assert.Equal(4, count);
        TriangulationCandidate chosen = default;
        double bestDistance = double.PositiveInfinity;
        for (int i = 0; i < count; i++)
        {
            if (!candidates[i].Valid)
            {
                continue;
            }

            double dx = candidates[i].PositionM.X - target.X;
            double dy = candidates[i].PositionM.Y - target.Y;
            double dz = candidates[i].PositionM.Z - target.Z;
            double distSq = (dx * dx) + (dy * dy) + (dz * dz);
            if (distSq < bestDistance)
            {
                bestDistance = distSq;
                chosen = candidates[i];
            }
        }

        Assert.True(chosen.Valid);
        Assert.Equal(TrackConfidence.TentativeGhostAmbiguous, chosen.Confidence);

        var ambiguousPool = new BearingTrackPool(8);
        BearingStrobeObservation obsA = MakeStrobe(1, shipA, target, SensorDomain.Irst, 0x0C, 0.0005, 0.0005, true, 1.0);
        int idx = ambiguousPool.Update(in obsA, 100U);
        uint originalId = ambiguousPool.AsSpan()[idx].TrackId;
        Assert.False(ambiguousPool.AsSpan()[idx].Promoted);

        Assert.False(ambiguousPool.TryPromoteFromTriangulation(-1, in chosen, 0U, out Track3D none));
        Assert.False(none.Valid);
        Assert.False(ambiguousPool.TryPromoteFromTriangulation(ambiguousPool.Capacity, in chosen, 0U, out none));
        Assert.False(none.Valid);

        TriangulationCandidate invalid = default;
        Assert.False(ambiguousPool.TryPromoteFromTriangulation(idx, in invalid, 0U, out none));
        Assert.False(none.Valid);
        Assert.False(ambiguousPool.AsSpan()[idx].Promoted);

        Assert.True(ambiguousPool.TryPromoteFromTriangulation(idx, in chosen, 0U, out Track3D promoted));
        Assert.True(promoted.Valid);
        Assert.Equal(originalId, promoted.TrackId);
        Assert.Equal(TrackLifecycleState.Firm, promoted.State);
        Assert.Equal(SensorDomain.Triangulation, promoted.SourceDomain);
        Assert.Equal(TrackConfidence.TentativeGhostAmbiguous, promoted.Confidence);
        Assert.True(promoted.HasValidRange);
        Assert.Equal(chosen.PositionM.X, promoted.PositionM.X, 6);
        Assert.Equal(chosen.PositionM.Y, promoted.PositionM.Y, 6);
        Assert.Equal(chosen.PositionM.Z, promoted.PositionM.Z, 6);
        Assert.Equal(chosen.VelocityMps.X, promoted.VelocityMps.X, 6);
        Assert.Equal(chosen.VelocityMps.Y, promoted.VelocityMps.Y, 6);
        Assert.Equal(chosen.VelocityMps.Z, promoted.VelocityMps.Z, 6);
        AssertCov9Spd(in promoted.Covariance);

        BearingTrack slotTrack = ambiguousPool.AsSpan()[idx];
        Assert.True(slotTrack.Promoted);
        Assert.True(slotTrack.HasValidRange);
        Assert.Equal(TrackConfidence.TentativeGhostAmbiguous, slotTrack.Confidence);
        double expectedRange = Math.Sqrt(
            Math.Pow(chosen.PositionM.X - shipA.X, 2) +
            Math.Pow(chosen.PositionM.Y - shipA.Y, 2) +
            Math.Pow(chosen.PositionM.Z - shipA.Z, 2));
        Assert.Equal(expectedRange, slotTrack.RangeM, 6);
        Assert.True(slotTrack.RangeSigmaM > 0.0 && double.IsFinite(slotTrack.RangeSigmaM));

        // Already-promoted tracks cannot be re-promoted and retain their state.
        Assert.False(ambiguousPool.TryPromoteFromTriangulation(idx, in chosen, 999U, out Track3D second));
        Assert.False(second.Valid);
        Assert.Equal(originalId, ambiguousPool.AsSpan()[idx].TrackId);

        // The same gate preserves a nominal resolution when a third ship has broken the ghost.
        var nominalPool = new BearingTrackPool(8);
        int nominalIdx = nominalPool.Update(in obsA, 100U);
        TriangulationCandidate resolved = chosen with { Confidence = TrackConfidence.Nominal };
        Assert.True(nominalPool.TryPromoteFromTriangulation(nominalIdx, in resolved, 42U, out Track3D nominalTrack));
        Assert.Equal(42U, nominalTrack.TrackId);
        Assert.Equal(TrackConfidence.Nominal, nominalTrack.Confidence);
        Assert.Equal(TrackConfidence.Nominal, nominalPool.AsSpan()[nominalIdx].Confidence);
        Assert.True(nominalPool.AsSpan()[nominalIdx].Promoted);
    }
}
