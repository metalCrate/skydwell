using System;
using SimCore;
using SimCore.Contracts;
using Xunit;

namespace SimTests;

public sealed class AntennaTaperTests
{
    [Fact]
    public void TaperMatchesFrozenGaussianLawWithExactMainHalfPowerFloorAndContinuity()
    {
        var pattern = new RfAntennaPattern { MainlobeGainLin = 2000.0, HalfBeamwidthRad = 0.25, SidelobeGainLin = 2.0 };
        Assert.Equal(2000.0, RfCulling.EvaluateAntennaGainLin(in pattern, 1.0));
        Assert.Equal(pattern.MainlobeGainLin, RfCulling.EvaluateAntennaGainLin(in pattern, Math.Cos(0.0)));
        Assert.Equal(pattern.MainlobeGainLin, RfCulling.EvaluateAntennaGainLin(in pattern, 1.5));

        // Exactly -3 dB at theta = half beamwidth: 2000 * 2^-1 = 1000.
        double atHalf = RfCulling.EvaluateAntennaGainLin(in pattern, Math.Cos(pattern.HalfBeamwidthRad));
        Assert.InRange(atHalf, 999.999999999, 1000.000000001);

        // Just on either side of the old hard cone edge the gain stays near 1000
        // (the old step jumped between 2000 and the 2.0 sidelobe floor).
        double inside = RfCulling.EvaluateAntennaGainLin(in pattern, Math.Cos(pattern.HalfBeamwidthRad - 1e-6));
        double outside = RfCulling.EvaluateAntennaGainLin(in pattern, Math.Cos(pattern.HalfBeamwidthRad + 1e-6));
        Assert.InRange(inside, 999.0, 1001.0);
        Assert.InRange(outside, 999.0, 1001.0);
        Assert.True(Math.Abs(inside - outside) < 0.02, $"Taper must be continuous at the half-beamwidth (inside {inside}, outside {outside}).");
        Assert.True(inside > outside);

        // Far off axis the taper underflows below the absolute floor, so the floor is exact.
        double farGain = RfCulling.EvaluateAntennaGainLin(in pattern, Math.Cos(1.5));
        Assert.Equal(pattern.SidelobeGainLin, farGain);
        Assert.Equal(pattern.SidelobeGainLin, RfCulling.EvaluateAntennaGainLin(in pattern, -1.0));

        // A floor above the half-power value dominates both sides of the cone edge.
        var highFloor = pattern with { SidelobeGainLin = 1500.0 };
        Assert.Equal(1500.0, RfCulling.EvaluateAntennaGainLin(in highFloor, Math.Cos(highFloor.HalfBeamwidthRad)));
        Assert.Equal(1500.0, RfCulling.EvaluateAntennaGainLin(in highFloor, Math.Cos(1.5)));

        // Every angle matches the frozen formula, is bounded, and is monotone non-increasing.
        double previous = double.PositiveInfinity;
        for (int deg = 0; deg <= 180; deg++)
        {
            double theta = deg * Math.PI / 180.0;
            double cos = Math.Cos(theta);
            double measured = RfCulling.EvaluateAntennaGainLin(in pattern, cos);
            double ratio = Math.Acos(cos) / pattern.HalfBeamwidthRad;
            double expected = Math.Max(pattern.SidelobeGainLin, pattern.MainlobeGainLin * Math.Pow(2.0, -(ratio * ratio)));
            Assert.InRange(Math.Abs(measured - expected), 0.0, 1e-10 * Math.Max(1.0, expected));
            Assert.InRange(measured, pattern.SidelobeGainLin, pattern.MainlobeGainLin);
            Assert.True(measured <= previous + 1e-12, $"Gain must not rise with off-boresight angle at {deg} deg.");
            previous = measured;
        }
    }

    [Fact]
    public void FullSpherePatternsIgnoreOffBoresightAngleAndEmitterReceiverWrappersShareTheTaper()
    {
        var fullSphere = new RfAntennaPattern { MainlobeGainLin = 50.0, HalfBeamwidthRad = Math.PI, SidelobeGainLin = 0.1 };
        var edgeFullSphere = fullSphere with { HalfBeamwidthRad = Math.PI - 1e-9 };
        Assert.Equal(50.0, RfCulling.EvaluateAntennaGainLin(in fullSphere, -1.0));
        Assert.Equal(50.0, RfCulling.EvaluateAntennaGainLin(in fullSphere, 0.0));
        Assert.Equal(50.0, RfCulling.EvaluateAntennaGainLin(in fullSphere, 1.0));
        Assert.Equal(50.0, RfCulling.EvaluateAntennaGainLin(in edgeFullSphere, -0.5));

        var pattern = new RfAntennaPattern { MainlobeGainLin = 2000.0, HalfBeamwidthRad = 0.25, SidelobeGainLin = 2.0 };
        const double Theta = 0.125;
        Vec3d direction = new(Math.Cos(Theta), Math.Sin(Theta), 0.0);
        Vec3d endpoint = new(direction.X * 1000.0, direction.Y * 1000.0, 0.0);
        double expected = RfCulling.EvaluateAntennaGainLin(in pattern, direction.X);
        Assert.InRange(expected, 1681.79, 1681.80); // 2000 * 2^-(0.5)^2

        var emission = new RfEmission
        {
            PositionM = default,
            BeamDirection = new Vec3d(1.0, 0.0, 0.0),
            Antenna = pattern,
        };
        Assert.Equal(expected, RfCulling.ComputeEmitterGainTowardReceiver(in emission, endpoint), 10);
        var receiver = new RfReceiverSpec { Antenna = pattern };
        Assert.Equal(expected, RfCulling.ComputeReceiverGainTowardEmitter(in receiver, new Vec3d(1.0, 0.0, 0.0), endpoint, default), 10);

        RfEmission invalidAim = emission with { BeamDirection = default };
        Assert.Equal(2.0, RfCulling.ComputeEmitterGainTowardReceiver(in invalidAim, endpoint));
        RfEmission farAim = emission with { BeamDirection = new Vec3d(-1.0, 0.0, 0.0) };
        Assert.Equal(2.0, RfCulling.ComputeEmitterGainTowardReceiver(in farAim, endpoint));
        Assert.Equal(2.0, RfCulling.ComputeReceiverGainTowardEmitter(in receiver, default, endpoint, default));
        Assert.Equal(2.0, RfCulling.ComputeReceiverGainTowardEmitter(in receiver, new Vec3d(-1.0, 0.0, 0.0), endpoint, default));
    }
}
