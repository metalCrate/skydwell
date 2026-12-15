using System;
using SimCore.Contracts;

namespace SimCore;

public static class SimMath
{
    public static double SafeAcos(double value) => Math.Acos(Math.Clamp(value, -1, 1));
    public static double SafeAsin(double value) => Math.Asin(Math.Clamp(value, -1, 1));
    public static double SafeCos(double radians) => double.IsFinite(radians) ? Math.Cos(radians) : double.NaN;

    public static double SafeDiv(double numerator, double denominator, double fallback)
    {
        double result = numerator / denominator;
        return double.IsFinite(result) ? result : fallback;
    }

    public static Vec3d SafeNormalize(Vec3d value)
    {
        double scale = Math.Max(Math.Abs(value.X), Math.Max(Math.Abs(value.Y), Math.Abs(value.Z)));
        if (scale == 0)
        {
            return default;
        }

        double x = value.X / scale;
        double y = value.Y / scale;
        double z = value.Z / scale;
        double length = Math.Sqrt(x * x + y * y + z * z);
        return new Vec3d(x / length, y / length, z / length);
    }
}
