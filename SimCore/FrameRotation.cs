using System;
using SimCore.Contracts;

namespace SimCore;

public static class FrameRotation
{
    public static Quatd BodyToWorld(double yaw, double pitch, double roll) =>
        Multiply(new Quatd(Math.Sqrt(0.5), Math.Sqrt(0.5), 0, 0),
            Multiply(Axis(0, 0, 1, yaw), Multiply(Axis(0, 1, 0, pitch), Axis(1, 0, 0, roll))));

    public static Vec3d Rotate(Quatd rotation, Vec3d vector)
    {
        Quatd inverse = Inverse(rotation);
        Quatd result = Multiply(Multiply(rotation, new Quatd(vector.X, vector.Y, vector.Z, 0)), inverse);
        return new Vec3d(result.X, result.Y, result.Z);
    }

    public static Quatd Inverse(Quatd unit) => new(-unit.X, -unit.Y, -unit.Z, unit.W);

    private static Quatd Axis(double x, double y, double z, double angle)
    {
        (double sine, double cosine) = Math.SinCos(angle * 0.5);
        return new Quatd(x * sine, y * sine, z * sine, cosine);
    }

    internal static Quatd Multiply(Quatd a, Quatd b) => new(
        a.W * b.X + a.X * b.W + a.Y * b.Z - a.Z * b.Y,
        a.W * b.Y - a.X * b.Z + a.Y * b.W + a.Z * b.X,
        a.W * b.Z + a.X * b.Y - a.Y * b.X + a.Z * b.W,
        a.W * b.W - a.X * b.X - a.Y * b.Y - a.Z * b.Z);
}
