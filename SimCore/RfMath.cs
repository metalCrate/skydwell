using System;
using SimCore.Contracts;

namespace SimCore;

/// <summary>
/// Analytical RF propagation, horizon, atmospheric loss, link-budget, jamming, and RCS helpers
/// anchored to NAWCWD TP 8347 and ITU-R P.676 / P.834.
/// </summary>
public static class RfMath
{
    public const double SpeedOfLightMps = 299_792_458.0;
    public const double BoltzmannJPerK = 1.380649e-23;
    public const double ReferenceTemperatureK = 290.0;
    public const double EarthRadiusM = 6_371_000.0;
    public const double EffectiveEarthRadiusM = 8_495_000.0; // 4/3 * 6371 km rounded to match PlanarTerrainService

    private const double MinRangeM = 1e-3;
    private const double FourPi = 4.0 * Math.PI;
    private const double FourPiCubed = FourPi * FourPi * FourPi;

    // Lightweight tabulated ITU-R P.676 sea-level specific attenuation gamma(f, 0) in dB/km
    // (0.1 GHz..100 GHz: captures 22.2 GHz H2O peak and 60 GHz O2 absorption band).
    private static readonly double[] FreqGhzNodes = [0.1, 1.0, 3.0, 10.0, 18.0, 22.2, 30.0, 35.0, 60.0, 94.0, 100.0];
    private static readonly double[] GammaSeaLevelDbPerKm = [0.0005, 0.005, 0.009, 0.014, 0.055, 0.21, 0.095, 0.11, 15.0, 0.45, 0.60];

    /// <summary>
    /// Computes the 4/3-Earth effective radio line-of-sight horizon distance (meters)
    /// between heights <paramref name="height1M"/> and <paramref name="height2M"/> above MSL.
    /// </summary>
    public static double ComputeRadioHorizonM(double height1M, double height2M)
    {
        if (!double.IsFinite(height1M) || !double.IsFinite(height2M))
        {
            throw new ArgumentOutOfRangeException(nameof(height1M));
        }

        double h1 = Math.Max(0.0, height1M);
        double h2 = Math.Max(0.0, height2M);
        return Math.Sqrt(2.0 * EffectiveEarthRadiusM * h1) + Math.Sqrt(2.0 * EffectiveEarthRadiusM * h2);
    }

    /// <summary>
    /// Evaluates lightweight tabulated ITU-R P.676 specific attenuation gamma(f, h) in dB/km.
    /// </summary>
    public static double ComputeSpecificAttenuationDbPerKm(double frequencyHz, double altitudeM)
    {
        if (!double.IsFinite(frequencyHz) || frequencyHz <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(frequencyHz));
        }

        if (!double.IsFinite(altitudeM))
        {
            throw new ArgumentOutOfRangeException(nameof(altitudeM));
        }

        double freqGhz = frequencyHz * 1e-9;
        double gamma0 = InterpolateLogClamped(freqGhz, FreqGhzNodes, GammaSeaLevelDbPerKm);
        double clampedAltM = Math.Max(0.0, altitudeM);
        // Tropospheric gas scale height (~5.5 km) attenuates specific absorption with altitude.
        return gamma0 * Math.Exp(-clampedAltM / 5500.0);
    }

    /// <summary>
    /// Computes linear atmospheric path loss L_atm >= 1.0 over slant range <paramref name="rangeM"/>.
    /// </summary>
    public static double ComputeAtmosphericLossLin(double rangeM, double frequencyHz, double avgAltitudeM, bool twoWay)
    {
        if (!double.IsFinite(rangeM) || rangeM < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(rangeM));
        }

        double gammaDbPerKm = ComputeSpecificAttenuationDbPerKm(frequencyHz, avgAltitudeM);
        double rangeKm = rangeM * 1e-3;
        double legs = twoWay ? 2.0 : 1.0;
        double lossDb = Math.Min(300.0, legs * gammaDbPerKm * rangeKm);
        return Math.Pow(10.0, 0.1 * lossDb);
    }

    /// <summary>
    /// Computes the two-way radar path-gain factor: lambda^2 / ((4*pi)^3 * R_tx^2 * R_rx^2).
    /// When txPosM == rxPosM, this reduces to the monostatic 1/R^4 radar range equation factor.
    /// </summary>
    public static double ComputePathLossLin(Vec3d txPosM, Vec3d targetPosM, Vec3d rxPosM, double wavelengthM)
    {
        RequireFinite(txPosM, nameof(txPosM));
        RequireFinite(targetPosM, nameof(targetPosM));
        RequireFinite(rxPosM, nameof(rxPosM));
        if (!double.IsFinite(wavelengthM) || wavelengthM <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(wavelengthM));
        }

        double rTx = Math.Max(MinRangeM, Distance(txPosM, targetPosM));
        double rRx = Math.Max(MinRangeM, Distance(rxPosM, targetPosM));
        double rTxSq = rTx * rTx;
        double rRxSq = rRx * rRx;
        return (wavelengthM * wavelengthM) / (FourPiCubed * rTxSq * rRxSq);
    }

    /// <summary>
    /// Computes the one-way Friis free-space path-gain factor: lambda^2 / (4*pi*R)^2.
    /// </summary>
    public static double ComputeOneWayPathGainLin(Vec3d txPosM, Vec3d rxPosM, double wavelengthM)
    {
        RequireFinite(txPosM, nameof(txPosM));
        RequireFinite(rxPosM, nameof(rxPosM));
        if (!double.IsFinite(wavelengthM) || wavelengthM <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(wavelengthM));
        }

        double r = Math.Max(MinRangeM, Distance(txPosM, rxPosM));
        double denom = FourPi * r;
        return (wavelengthM * wavelengthM) / (denom * denom);
    }

    /// <summary>
    /// Computes 1-way received power (W): P_r = (P_t * G_t * G_r * lambda^2) / ((4*pi*R)^2 * L_t * L_r * L_atm * L_pol).
    /// </summary>
    public static double ComputeOneWayReceivedPowerW(
        double txPowerW,
        double txGainLin,
        double rxGainLin,
        double wavelengthM,
        double rangeM,
        double totalLossLin = 1.0)
    {
        ValidatePositive(txPowerW, nameof(txPowerW), allowZero: true);
        ValidatePositive(txGainLin, nameof(txGainLin));
        ValidatePositive(rxGainLin, nameof(rxGainLin));
        ValidatePositive(wavelengthM, nameof(wavelengthM));
        ValidatePositive(rangeM, nameof(rangeM), allowZero: true);
        ValidatePositive(totalLossLin, nameof(totalLossLin));

        double r = Math.Max(MinRangeM, rangeM);
        double denom = FourPi * r;
        double pathGain = (wavelengthM * wavelengthM) / (denom * denom);
        return (txPowerW * txGainLin * rxGainLin * pathGain) / totalLossLin;
    }

    /// <summary>
    /// Computes 2-way monostatic received skin-return power (W):
    /// P_r = (P_t * G_t * G_r * lambda^2 * sigma) / ((4*pi)^3 * R^4 * L_sys * L_atm^2).
    /// </summary>
    public static double ComputeTwoWayReceivedPowerW(
        double txPowerW,
        double txGainLin,
        double rxGainLin,
        double wavelengthM,
        double rcsM2,
        double rangeM,
        double totalLossLin = 1.0)
    {
        ValidatePositive(txPowerW, nameof(txPowerW), allowZero: true);
        ValidatePositive(txGainLin, nameof(txGainLin));
        ValidatePositive(rxGainLin, nameof(rxGainLin));
        ValidatePositive(wavelengthM, nameof(wavelengthM));
        ValidatePositive(rcsM2, nameof(rcsM2), allowZero: true);
        ValidatePositive(rangeM, nameof(rangeM), allowZero: true);
        ValidatePositive(totalLossLin, nameof(totalLossLin));

        double r = Math.Max(MinRangeM, rangeM);
        double r2 = r * r;
        double pathGain = (wavelengthM * wavelengthM) / (FourPiCubed * r2 * r2);
        return (txPowerW * txGainLin * rxGainLin * rcsM2 * pathGain) / totalLossLin;
    }

    /// <summary>
    /// Computes 2-way bistatic received skin-return power (W):
    /// P_r = (P_t * G_t * G_r * lambda^2 * sigma_b) / ((4*pi)^3 * R_tx^2 * R_rx^2 * L_total).
    /// </summary>
    public static double ComputeBistaticReceivedPowerW(
        double txPowerW,
        double txGainLin,
        double rxGainLin,
        double wavelengthM,
        double bistaticRcsM2,
        Vec3d txPosM,
        Vec3d targetPosM,
        Vec3d rxPosM,
        double totalLossLin = 1.0)
    {
        ValidatePositive(txPowerW, nameof(txPowerW), allowZero: true);
        ValidatePositive(txGainLin, nameof(txGainLin));
        ValidatePositive(rxGainLin, nameof(rxGainLin));
        ValidatePositive(wavelengthM, nameof(wavelengthM));
        ValidatePositive(bistaticRcsM2, nameof(bistaticRcsM2), allowZero: true);
        ValidatePositive(totalLossLin, nameof(totalLossLin));

        double pathGain = ComputePathLossLin(txPosM, targetPosM, rxPosM, wavelengthM);
        return (txPowerW * txGainLin * rxGainLin * bistaticRcsM2 * pathGain) / totalLossLin;
    }

    /// <summary>
    /// Computes receiver thermal noise floor: N_0 = k_B * T_0 * F_n * B_n (Watts).
    /// </summary>
    public static double ComputeThermalNoisePowerW(
        double noiseFigureLin,
        double bandwidthHz,
        double temperatureK = ReferenceTemperatureK)
    {
        ValidatePositive(noiseFigureLin, nameof(noiseFigureLin));
        ValidatePositive(bandwidthHz, nameof(bandwidthHz));
        ValidatePositive(temperatureK, nameof(temperatureK));
        return BoltzmannJPerK * temperatureK * noiseFigureLin * bandwidthHz;
    }

    /// <summary>
    /// Computes monostatic self-screening jamming-to-signal ratio (J/S):
    /// J/S = (P_j * G_ja * 4*pi * R^2 * B_r) / (P_t * G_t * sigma * B_j * L_pol).
    /// </summary>
    public static double ComputeSelfScreeningJsLin(
        double jammerPowerW,
        double jammerAntennaGainLin,
        double rangeM,
        double radarPowerW,
        double radarGainLin,
        double targetRcsM2,
        double radarBandwidthHz,
        double jammerBandwidthHz,
        double polLossLin = 1.0)
    {
        ValidatePositive(jammerPowerW, nameof(jammerPowerW), allowZero: true);
        ValidatePositive(jammerAntennaGainLin, nameof(jammerAntennaGainLin));
        ValidatePositive(rangeM, nameof(rangeM), allowZero: true);
        ValidatePositive(radarPowerW, nameof(radarPowerW));
        ValidatePositive(radarGainLin, nameof(radarGainLin));
        ValidatePositive(targetRcsM2, nameof(targetRcsM2));
        ValidatePositive(radarBandwidthHz, nameof(radarBandwidthHz));
        ValidatePositive(jammerBandwidthHz, nameof(jammerBandwidthHz));
        ValidatePositive(polLossLin, nameof(polLossLin));

        double r = Math.Max(MinRangeM, rangeM);
        double numerator = jammerPowerW * jammerAntennaGainLin * FourPi * (r * r) * radarBandwidthHz;
        double denominator = radarPowerW * radarGainLin * targetRcsM2 * jammerBandwidthHz * polLossLin;
        return SimMath.SafeDiv(numerator, denominator, 0.0);
    }

    /// <summary>
    /// Computes stand-off jamming-to-signal ratio (J/S) where the jammer enters via <paramref name="radarRxGainTowardJammerLin"/>
    /// (typically a sidelobe gain) from range <paramref name="jammerRangeM"/> while the target is at <paramref name="targetRangeM"/>.
    /// </summary>
    public static double ComputeStandOffJsLin(
        double jammerPowerW,
        double jammerAntennaGainLin,
        double radarRxGainTowardJammerLin,
        double jammerRangeM,
        double radarPowerW,
        double radarMainGainLin,
        double targetRcsM2,
        double targetRangeM,
        double radarBandwidthHz,
        double jammerBandwidthHz,
        double polLossLin = 1.0)
    {
        ValidatePositive(jammerPowerW, nameof(jammerPowerW), allowZero: true);
        ValidatePositive(jammerAntennaGainLin, nameof(jammerAntennaGainLin));
        ValidatePositive(radarRxGainTowardJammerLin, nameof(radarRxGainTowardJammerLin), allowZero: true);
        ValidatePositive(jammerRangeM, nameof(jammerRangeM), allowZero: true);
        ValidatePositive(radarPowerW, nameof(radarPowerW));
        ValidatePositive(radarMainGainLin, nameof(radarMainGainLin));
        ValidatePositive(targetRcsM2, nameof(targetRcsM2));
        ValidatePositive(targetRangeM, nameof(targetRangeM), allowZero: true);
        ValidatePositive(radarBandwidthHz, nameof(radarBandwidthHz));
        ValidatePositive(jammerBandwidthHz, nameof(jammerBandwidthHz));
        ValidatePositive(polLossLin, nameof(polLossLin));

        double rJ = Math.Max(MinRangeM, jammerRangeM);
        double rT = Math.Max(MinRangeM, targetRangeM);
        double rT4 = (rT * rT) * (rT * rT);
        double numerator = jammerPowerW * jammerAntennaGainLin * radarRxGainTowardJammerLin * FourPi * rT4 * radarBandwidthHz;
        double denominator = radarPowerW * radarMainGainLin * radarMainGainLin * targetRcsM2 * (rJ * rJ) * jammerBandwidthHz * polLossLin;
        return SimMath.SafeDiv(numerator, denominator, 0.0);
    }

    /// <summary>
    /// Computes self-screening burn-through range R_BT (meters):
    /// R_BT = sqrt((P_t * G_t * sigma * (B_j / B_r)) / (4*pi * P_j * G_ja * (J/S)_min * L_pol)).
    /// </summary>
    public static double ComputeBurnThroughRangeM(
        double radarPowerW,
        double radarGainLin,
        double targetRcsM2,
        double jammerBandwidthHz,
        double radarBandwidthHz,
        double jammerPowerW,
        double jammerAntennaGainLin,
        double minJsLin = 1.0,
        double polLossLin = 1.0)
    {
        ValidatePositive(radarPowerW, nameof(radarPowerW), allowZero: true);
        ValidatePositive(radarGainLin, nameof(radarGainLin));
        ValidatePositive(targetRcsM2, nameof(targetRcsM2), allowZero: true);
        ValidatePositive(jammerBandwidthHz, nameof(jammerBandwidthHz));
        ValidatePositive(radarBandwidthHz, nameof(radarBandwidthHz));
        ValidatePositive(jammerPowerW, nameof(jammerPowerW));
        ValidatePositive(jammerAntennaGainLin, nameof(jammerAntennaGainLin));
        ValidatePositive(minJsLin, nameof(minJsLin));
        ValidatePositive(polLossLin, nameof(polLossLin));

        double numerator = radarPowerW * radarGainLin * targetRcsM2 * (jammerBandwidthHz / radarBandwidthHz);
        double denominator = FourPi * jammerPowerW * jammerAntennaGainLin * minJsLin * polLossLin;
        return Math.Sqrt(SimMath.SafeDiv(numerator, denominator, 0.0));
    }

    /// <summary>
    /// Computes unambiguous pulse range R_unamb = c / (2 * PRF) in meters.
    /// </summary>
    public static double ComputeUnambiguousRangeM(double prfHz)
    {
        ValidatePositive(prfHz, nameof(prfHz));
        return SpeedOfLightMps / (2.0 * prfHz);
    }

    /// <summary>
    /// Computes unambiguous radial velocity v_unamb = (lambda * PRF) / 2 in m/s.
    /// </summary>
    public static double ComputeUnambiguousVelocityMps(double wavelengthM, double prfHz)
    {
        ValidatePositive(wavelengthM, nameof(wavelengthM));
        ValidatePositive(prfHz, nameof(prfHz));
        return 0.5 * wavelengthM * prfHz;
    }

    /// <summary>
    /// Evaluates aspect- and band-dependent RCS (m^2) using local target-frame transmitter/receiver directions
    /// (pointing from target toward Tx/Rx; body +X is nose, +Y is starboard, +Z is up).
    /// </summary>
    public static double QueryRcsM2(in RcsProfile profile, Vec3d txDirLocal, Vec3d rxDirLocal, RfBand band)
    {
        RequireFinite(txDirLocal, nameof(txDirLocal));
        RequireFinite(rxDirLocal, nameof(rxDirLocal));
        if (!double.IsFinite(profile.NoseRcsM2) || profile.NoseRcsM2 <= 0.0 ||
            !double.IsFinite(profile.BeamRcsM2) || profile.BeamRcsM2 <= 0.0 ||
            !double.IsFinite(profile.TailRcsM2) || profile.TailRcsM2 <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(profile));
        }

        Vec3d txUnit = SimMath.SafeNormalize(txDirLocal);
        Vec3d rxUnit = SimMath.SafeNormalize(rxDirLocal);
        Vec3d bisector = SimMath.SafeNormalize(new Vec3d(
            txUnit.X + rxUnit.X,
            txUnit.Y + rxUnit.Y,
            txUnit.Z + rxUnit.Z));

        double cosAspect = (bisector.X == 0.0 && bisector.Y == 0.0 && bisector.Z == 0.0)
            ? txUnit.X
            : bisector.X;

        double noseWeight = Math.Max(0.0, cosAspect);
        double tailWeight = Math.Max(0.0, -cosAspect);
        double beamWeight = Math.Max(0.0, 1.0 - (cosAspect * cosAspect));
        double norm = noseWeight + tailWeight + beamWeight;
        double baseRcs = SimMath.SafeDiv(
            (noseWeight * profile.NoseRcsM2) + (beamWeight * profile.BeamRcsM2) + (tailWeight * profile.TailRcsM2),
            norm,
            profile.BeamRcsM2);

        return baseRcs * BandResonanceMultiplier(band);
    }

    /// <summary>
    /// World-backed RCS query signature locked in CONTRACTS.md.
    /// Validates that the target handle is alive in the world before evaluating the RCS profile.
    /// </summary>
    public static double QueryRcsM2(in SimWorld world, EntityHandle target, Vec3d txDirLocal, Vec3d rxDirLocal, RfBand band)
    {
        if (!world.Entities.IsAlive(target))
        {
            throw new ArgumentException("Target entity handle is not alive.", nameof(target));
        }

        var defaultProfile = new RcsProfile
        {
            NoseRcsM2 = 1.5,
            BeamRcsM2 = 12.0,
            TailRcsM2 = 4.0,
        };
        return QueryRcsM2(in defaultProfile, txDirLocal, rxDirLocal, band);
    }

    private static double InterpolateLogClamped(double x, double[] xs, double[] ys)
    {
        if (x <= xs[0])
        {
            return ys[0];
        }

        int last = xs.Length - 1;
        if (x >= xs[last])
        {
            return ys[last];
        }

        for (int i = 0; i < last; i++)
        {
            if (x <= xs[i + 1])
            {
                double t = (x - xs[i]) / (xs[i + 1] - xs[i]);
                return ys[i] + ((ys[i + 1] - ys[i]) * t);
            }
        }

        return ys[last];
    }

    private static double BandResonanceMultiplier(RfBand band)
    {
        if ((band & (RfBand.Vhf | RfBand.Uhf)) != 0)
        {
            return 1.35;
        }

        if ((band & (RfBand.L | RfBand.S)) != 0)
        {
            return 1.10;
        }

        if ((band & (RfBand.Ka | RfBand.W)) != 0)
        {
            return 0.85;
        }

        return 1.0;
    }

    private static double Distance(Vec3d a, Vec3d b)
    {
        double dx = a.X - b.X;
        double dy = a.Y - b.Y;
        double dz = a.Z - b.Z;
        return Math.Sqrt((dx * dx) + (dy * dy) + (dz * dz));
    }

    private static void ValidatePositive(double value, string name, bool allowZero = false)
    {
        if (!double.IsFinite(value) || (allowZero ? value < 0.0 : value <= 0.0))
        {
            throw new ArgumentOutOfRangeException(name);
        }
    }

    private static void RequireFinite(Vec3d v, string name)
    {
        if (!double.IsFinite(v.X) || !double.IsFinite(v.Y) || !double.IsFinite(v.Z))
        {
            throw new ArgumentOutOfRangeException(name);
        }
    }
}
