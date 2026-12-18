using System;
using SimCore;
using SimCore.Contracts;
using Xunit;

namespace SimTests;

public sealed class SensorErrorTests
{
    [Fact]
    public void OwnShipSensorErrorsValidateAndApplyToPositionVelocityAndAttitude()
    {
        OwnShipSensorError.None.Validate();
        Assert.True(OwnShipSensorError.None.IsZero);
        var error = new OwnShipSensorError(new Vec3d(10, -5, 2.5), new Vec3d(3, 4, -1), new Vec3d(0, 0, Math.PI * 0.5));
        error.Validate();
        Assert.False(error.IsZero);

        Quatd identity = new(0, 0, 0, 1);
        Quatd errorQuat = OwnShipSensorError.AttitudeErrorQuaternion(new Vec3d(0, 0, Math.PI * 0.5));
        Vec3d rotatedForward = FrameRotation.Rotate(errorQuat, new Vec3d(1, 0, 0));
        Assert.Equal(0.0, rotatedForward.X, 12);
        Assert.Equal(1.0, rotatedForward.Y, 12);
        Assert.Equal(0.0, rotatedForward.Z, 12);
        Quatd zeroQuat = OwnShipSensorError.AttitudeErrorQuaternion(default);
        Assert.Equal(1.0, zeroQuat.W, 15);

        Vec3d sensorPos = new(100, 200, 300);
        Vec3d sensorVel = new(50, 0, -10);
        Quatd sensorRot = identity;
        OwnShipSensorError.Apply(in error, ref sensorPos, ref sensorVel, ref sensorRot);
        Assert.Equal(new Vec3d(110, 195, 302.5), sensorPos);
        Assert.Equal(new Vec3d(53, 4, -11), sensorVel);
        Vec3d forward = FrameRotation.Rotate(sensorRot, new Vec3d(1, 0, 0));
        Assert.Equal(0.0, forward.X, 12);
        Assert.Equal(1.0, forward.Y, 12);

        // Zero error leaves all inputs unchanged (identity attitude).
        Vec3d samePos = new(1, 2, 3);
        Vec3d sameVel = new(4, 5, 6);
        Quatd sameRot = identity;
        OwnShipSensorError none = OwnShipSensorError.None;
        OwnShipSensorError.Apply(in none, ref samePos, ref sameVel, ref sameRot);
        Assert.Equal(new Vec3d(1, 2, 3), samePos);
        Assert.Equal(new Vec3d(4, 5, 6), sameVel);
        Assert.Equal(identity, sameRot);

        // Attitude-only error keeps position and velocity untouched.
        var attitudeOnly = new OwnShipSensorError(default, default, new Vec3d(0, 0, 0.1));
        Vec3d posOnly = new(7, 8, 9);
        Vec3d velOnly = new(1, 2, 3);
        Quatd rotOnly = identity;
        OwnShipSensorError.Apply(in attitudeOnly, ref posOnly, ref velOnly, ref rotOnly);
        Assert.Equal(new Vec3d(7, 8, 9), posOnly);
        Assert.Equal(new Vec3d(1, 2, 3), velOnly);
        Assert.NotEqual(identity, rotOnly);

        ArgumentOutOfRangeException badPos = Assert.Throws<ArgumentOutOfRangeException>(() => new OwnShipSensorError(
            new Vec3d(double.NaN, 0, 0), default, default).Validate());
        Assert.Equal("positionErrorM", badPos.ParamName);
        ArgumentOutOfRangeException badVel = Assert.Throws<ArgumentOutOfRangeException>(() => new OwnShipSensorError(
            default, new Vec3d(0, double.PositiveInfinity, 0), default).Validate());
        Assert.Equal("velocityErrorMps", badVel.ParamName);
        ArgumentOutOfRangeException badAtt = Assert.Throws<ArgumentOutOfRangeException>(() => new OwnShipSensorError(
            default, default, new Vec3d(0, 0, double.NaN)).Validate());
        Assert.Equal("attitudeErrorRad", badAtt.ParamName);
        Assert.Throws<ArgumentOutOfRangeException>(() => OwnShipSensorError.AttitudeErrorQuaternion(new Vec3d(double.PositiveInfinity, 0, 0)));
        // Finite but astronomically large rotation vectors are rejected rather than overflowing to NaN.
        Assert.Throws<ArgumentOutOfRangeException>(() => OwnShipSensorError.AttitudeErrorQuaternion(new Vec3d(1e200, 0, 0)));
        Assert.Throws<ArgumentOutOfRangeException>(() => new OwnShipSensorError(default, default, new Vec3d(1e200, 0, 0)).Validate());
        // A large but usable rotation vector remains finite.
        Quatd largeQuat = OwnShipSensorError.AttitudeErrorQuaternion(new Vec3d(1000, 0, 0));
        Assert.True(double.IsFinite(largeQuat.X) && double.IsFinite(largeQuat.W));
    }
}
