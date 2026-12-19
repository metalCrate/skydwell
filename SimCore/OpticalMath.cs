using System;
using SimCore.Contracts;

namespace SimCore;

/// <summary>
/// Shared optical/EO-IR geometry helpers. Optical links use the geometric Earth radius
/// (6,371,000 m); the RF-compatible 4/3-Earth radius (8,495,000 m) is kept alongside it
/// for horizon comparisons and terrain raycast parity checks.
/// </summary>
public static class OpticalMath
{
    /// <summary>Geometric Earth radius used by every optical horizon and terrain calculation, in metres.</summary>
    public const double OpticalEarthRadiusM = 6_371_000.0;

    /// <summary>Effective 4/3-Earth radius used by legacy RF line-of-sight calculations, in metres.</summary>
    public const double RfFourThirdsRadiusM = 8_495_000.0;

    /// <summary>
    /// Radio/optical geometric horizon distance in metres for two observer heights above a
    /// spherical Earth: sqrt(h1*(2R+h1)) + sqrt(h2*(2R+h2)), with h in metres and R the
    /// selected effective radius. Heights must be finite and nonnegative.
    /// </summary>
    public static double ComputeHorizonM(double h1M, double h2M, HorizonModel horizon)
    {
        double radiusM = horizon switch
        {
            HorizonModel.RfFourThirds => RfFourThirdsRadiusM,
            HorizonModel.OpticalGeometric => OpticalEarthRadiusM,
            _ => throw new ArgumentOutOfRangeException(nameof(horizon)),
        };

        return ComputeHorizonForRadiusM(h1M, h2M, radiusM);
    }

    /// <summary>Optical geometric horizon distance in metres using R_Earth = 6,371,000 m.</summary>
    public static double ComputeOpticalHorizonM(double h1M, double h2M) =>
        ComputeHorizonForRadiusM(h1M, h2M, OpticalEarthRadiusM);

    /// <summary>RF 4/3-Earth horizon distance in metres using R = 8,495,000 m.</summary>
    public static double ComputeRfHorizonM(double h1M, double h2M) =>
        ComputeHorizonForRadiusM(h1M, h2M, RfFourThirdsRadiusM);

    private static double ComputeHorizonForRadiusM(double h1M, double h2M, double radiusM)
    {
        if (!double.IsFinite(h1M) || h1M < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(h1M), "Horizon height must be finite and nonnegative.");
        }

        if (!double.IsFinite(h2M) || h2M < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(h2M), "Horizon height must be finite and nonnegative.");
        }

        return Math.Sqrt(h1M * ((2.0 * radiusM) + h1M)) + Math.Sqrt(h2M * ((2.0 * radiusM) + h2M));
    }
}
