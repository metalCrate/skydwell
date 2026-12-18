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
        ValidateComponents(PositionErrorM, VelocityErrorMps, AttitudeErrorRad);
    }

    /// <summary>Validates components with the offending parameter name; also rejects unusably large rotation vectors.</summary>
    public static void ValidateComponents(Vec3d positionErrorM, Vec3d velocityErrorMps, Vec3d attitudeErrorRad)
    {
        if (!double.IsFinite(positionErrorM.X) || !double.IsFinite(positionErrorM.Y) || !double.IsFinite(positionErrorM.Z))
        {
            throw new ArgumentOutOfRangeException(nameof(positionErrorM), "Own-ship sensor error injection requires finite position, velocity and attitude errors.");
        }

        if (!double.IsFinite(velocityErrorMps.X) || !double.IsFinite(velocityErrorMps.Y) || !double.IsFinite(velocityErrorMps.Z))
        {
            throw new ArgumentOutOfRangeException(nameof(velocityErrorMps), "Own-ship sensor error injection requires finite position, velocity and attitude errors.");
        }

        if (!double.IsFinite(attitudeErrorRad.X) || !double.IsFinite(attitudeErrorRad.Y) || !double.IsFinite(attitudeErrorRad.Z))
        {
            throw new ArgumentOutOfRangeException(nameof(attitudeErrorRad), "Own-ship sensor error injection requires finite position, velocity and attitude errors.");
        }

        try
        {
            _ = AttitudeErrorQuaternion(attitudeErrorRad);
        }
        catch (ArgumentOutOfRangeException exception)
        {
            throw new ArgumentOutOfRangeException(nameof(attitudeErrorRad), exception.Message);
        }
    }

    /// <summary>Axis-angle quaternion for an attitude rotation vector in radians (identity for zero).</summary>
    public static Quatd AttitudeErrorQuaternion(Vec3d rotationVectorRad)
    {
        if (!double.IsFinite(rotationVectorRad.X) || !double.IsFinite(rotationVectorRad.Y) || !double.IsFinite(rotationVectorRad.Z))
        {
            throw new ArgumentOutOfRangeException(nameof(rotationVectorRad));
        }

        double maxAbs = Math.Max(Math.Abs(rotationVectorRad.X), Math.Max(Math.Abs(rotationVectorRad.Y), Math.Abs(rotationVectorRad.Z)));
        if (maxAbs <= 0.0)
        {
            return new Quatd(0.0, 0.0, 0.0, 1.0);
        }

        // Overflow-safe magnitude: normalize by the largest component before squaring.
        double nx = rotationVectorRad.X / maxAbs;
        double ny = rotationVectorRad.Y / maxAbs;
        double nz = rotationVectorRad.Z / maxAbs;
        double angle = maxAbs * Math.Sqrt((nx * nx) + (ny * ny) + (nz * nz));
        if (!double.IsFinite(angle) || angle > 1.0e6)
        {
            throw new ArgumentOutOfRangeException(nameof(rotationVectorRad), "Attitude error rotation vector magnitude must be finite and at most 1e6 radians.");
        }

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
