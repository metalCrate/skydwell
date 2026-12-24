using SimCore.Contracts;

namespace RadarViewer;

internal sealed class TargetState
{
    public required int Id { get; init; }
    public required string ScriptLabel { get; init; }
    public required Vec3d InitialPositionM { get; init; }
    public required Vec3d InitialVelocityMps { get; init; }
    public Vec3d PositionM { get; set; }
    public Vec3d VelocityMps { get; set; }
    public Quatd BodyToWorld { get; init; }
    public double RadarLengthM { get; init; }
}

/// <summary>
/// Synthetic air picture for the viewer. These are ordinary moving RF target
/// descriptors consumed by the same public receiver API as any other caller.
/// </summary>
internal static class TargetScript
{
    private static readonly TargetSeed[] Seeds =
    [
        new(1, -49.0, 48_000.0, 155.0, +25.0, -150.0, 15.0),
        new(2, -38.0, 31_000.0, 225.0, -20.0, +80.0, 15.0),
        new(3, -29.0, 50_000.0, 140.0, +40.0, +120.0, 16.0),
        new(4, -19.0, 24_000.0, 190.0, -35.0, -60.0, 15.0),
        new(5, -9.0, 42_000.0, 175.0, +55.0, +140.0, 15.0),
        new(6, +2.0, 18_000.0, 240.0, +15.0, -100.0, 14.0),
        new(7, +9.0, 36_000.0, 165.0, -50.0, +50.0, 15.0),
        new(8, +18.0, 52_000.0, 150.0, +30.0, -120.0, 16.0),
        new(9, +28.0, 28_000.0, 205.0, -20.0, +90.0, 15.0),
        new(10, +37.0, 44_000.0, 160.0, +40.0, -80.0, 15.0),
        new(11, +46.0, 34_000.0, 195.0, -30.0, +160.0, 16.0),
        new(12, +53.0, 22_000.0, 230.0, +25.0, -40.0, 15.0),
    ];

    public static TargetState[] Build(string presetId)
    {
        var targets = new TargetState[Seeds.Length];
        for (int i = 0; i < Seeds.Length; i++)
        {
            TargetSeed seed = Seeds[i];
            double azRad = seed.AzimuthDeg * Math.PI / 180.0;
            var sinCos = Math.SinCos(azRad);
            double ux = sinCos.Cos;
            double uy = sinCos.Sin;
            double rangeM = seed.RangeM;
            var initialPosition = new Vec3d(
                rangeM * ux,
                rangeM * uy,
                5000.0 + seed.AltitudeOffsetM);
            var initialVelocity = new Vec3d(
                (-seed.ClosingMps * ux) + (-seed.CrossMps * uy),
                (-seed.ClosingMps * uy) + (seed.CrossMps * ux),
                0.0);
            targets[i] = new TargetState
            {
                Id = seed.Id,
                ScriptLabel = presetId == RadarPresets.MechanicalId ? "MSA TARGET" : "ESA TARGET",
                InitialPositionM = initialPosition,
                InitialVelocityMps = initialVelocity,
                PositionM = initialPosition,
                VelocityMps = initialVelocity,
                BodyToWorld = new Quatd(0.0, 0.0, 0.0, 1.0),
                RadarLengthM = seed.RadarLengthM,
            };
        }

        return targets;
    }

    public static void Reset(TargetState[] targets)
    {
        foreach (TargetState target in targets)
        {
            target.PositionM = target.InitialPositionM;
            target.VelocityMps = target.InitialVelocityMps;
        }
    }

    public static void Advance(TargetState[] targets, double dt)
    {
        foreach (TargetState target in targets)
        {
            Vec3d velocity = target.VelocityMps;
            target.PositionM = new Vec3d(
                target.PositionM.X + (velocity.X * dt),
                target.PositionM.Y + (velocity.Y * dt),
                target.PositionM.Z + (velocity.Z * dt));
        }
    }

    private readonly record struct TargetSeed(
        int Id,
        double AzimuthDeg,
        double RangeM,
        double ClosingMps,
        double CrossMps,
        double AltitudeOffsetM,
        double RadarLengthM);
}
