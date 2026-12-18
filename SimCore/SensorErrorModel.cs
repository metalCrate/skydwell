using System;
using SimCore.Contracts;

namespace SimCore;

/// <summary>
/// Optional own-ship navigation/sensor error injection hook (R3-D/E, audit #13 partial).
/// Errors are applied in the world frame to sensor inputs: position offset added to the sensor
/// position, velocity offset added to the sensor/platform velocity used by radar evaluation, and
/// an attitude rotation-vector (radians, XYZ world axes) composed onto the sensor-to-world
/// orientation. Default (all zero) is exact, preserving legacy behavior.
/// </summary>
public readonly record struct OwnShipSensorError(Vec3d PositionErrorM, Vec3d VelocityErrorMps, Vec3d AttitudeErrorRad)
{
    public static OwnShipSensorError None => default;

    public bool IsZero =>
        PositionErrorM.X == 0.0 && PositionErrorM.Y == 0.0 && PositionErrorM.Z == 0.0 &&
        VelocityErrorMps.X == 0.0 && VelocityErrorMps.Y == 0.0 && VelocityErrorMps.Z == 0.0 &&
        AttitudeErrorRad.X == 0.0 && AttitudeErrorRad.Y == 0.0 && AttitudeErrorRad.Z == 0.0;

    public void Validate()
    {
        if (!double.IsFinite(PositionErrorM.X) || !double.IsFinite(PositionErrorM.Y) || !double.IsFinite(PositionErrorM.Z) ||
            !double.IsFinite(VelocityErrorMps.X) || !double.IsFinite(VelocityErrorMps.Y) || !double.IsFinite(VelocityErrorMps.Z) ||
            !double.IsFinite(AttitudeErrorRad.X) || !double.IsFinite(AttitudeErrorRad.Y) || !double.IsFinite(AttitudeErrorRad.Z))
        {
            throw new ArgumentOutOfRangeException(nameof(AttitudeErrorRad), "Own-ship sensor error injection requires finite position, velocity and attitude errors.");
        }
    }

    /// <summary>Axis-angle quaternion for an attitude rotation vector in radians (identity for zero).</summary>
    public static Quatd AttitudeErrorQuaternion(Vec3d rotationVectorRad)
    {
        if (!double.IsFinite(rotationVectorRad.X) || !double.IsFinite(rotationVectorRad.Y) || !double.IsFinite(rotationVectorRad.Z))
        {
            throw new ArgumentOutOfRangeException(nameof(rotationVectorRad));
        }

        double angleSq = (rotationVectorRad.X * rotationVectorRad.X) + (rotationVectorRad.Y * rotationVectorRad.Y) + (rotationVectorRad.Z * rotationVectorRad.Z);
        if (angleSq <= 0.0)
        {
            return new Quatd(0.0, 0.0, 0.0, 1.0);
        }

        double angle = Math.Sqrt(angleSq);
        double half = 0.5 * angle;
        double sine = Math.Sin(half);
        double scale = sine / angle;
        return new Quatd(rotationVectorRad.X * scale, rotationVectorRad.Y * scale, rotationVectorRad.Z * scale, Math.Cos(half));
    }

    /// <summary>Applies position/velocity offsets and world-frame attitude error to sensor inputs.</summary>
    public static void Apply(in OwnShipSensorError error, ref Vec3d sensorPosM, ref Vec3d sensorVelMps, ref Quatd sensorToWorld)
    {
        error.Validate();
        sensorPosM = new Vec3d(sensorPosM.X + error.PositionErrorM.X, sensorPosM.Y + error.PositionErrorM.Y, sensorPosM.Z + error.PositionErrorM.Z);
        sensorVelMps = new Vec3d(sensorVelMps.X + error.VelocityErrorMps.X, sensorVelMps.Y + error.VelocityErrorMps.Y, sensorVelMps.Z + error.VelocityErrorMps.Z);
        if (!error.IsZero && (error.AttitudeErrorRad.X != 0.0 || error.AttitudeErrorRad.Y != 0.0 || error.AttitudeErrorRad.Z != 0.0))
        {
            sensorToWorld = FrameRotation.Multiply(AttitudeErrorQuaternion(error.AttitudeErrorRad), sensorToWorld);
        }
    }
}
