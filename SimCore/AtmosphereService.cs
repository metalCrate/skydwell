using System;
using SimCore.Contracts;

namespace SimCore;

public readonly record struct WindKnot(double AltitudeM, Vec3d VelocityMps);

public sealed class GustField
{
    private readonly Vec3d minM;
    private readonly Vec3d sizeM;
    private readonly double startS;
    private readonly double durationS;
    private readonly Vec3d amplitudeMps;
    private readonly double phase;

    public GustField(Vec3d minM, Vec3d maxM, double startS, double endS, Vec3d amplitudeMps, ulong seed)
    {
        this.minM = minM;
        sizeM = new Vec3d(maxM.X - minM.X, maxM.Y - minM.Y, maxM.Z - minM.Z);
        this.startS = startS;
        durationS = endS - startS;
        this.amplitudeMps = amplitudeMps;
        if (!AtmosphereService.IsFinite(minM) || !AtmosphereService.IsFinite(maxM) ||
            !AtmosphereService.IsFinite(sizeM) || sizeM.X <= 0 || sizeM.Y <= 0 || sizeM.Z <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxM));
        }

        if (!double.IsFinite(startS) || startS < 0 || !double.IsFinite(endS) || durationS <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(endS));
        }

        if (!AtmosphereService.IsFinite(amplitudeMps))
        {
            throw new ArgumentOutOfRangeException(nameof(amplitudeMps));
        }

        var stream = new SplitMix64(seed);
        phase = (stream.NextUInt64() >> 11) * (Math.Tau / 9007199254740992.0);
    }

    internal Vec3d AmplitudeMps => amplitudeMps;

    internal Vec3d Sample(Vec3d positionM, double simTimeS)
    {
        double x = (positionM.X - minM.X) / sizeM.X;
        double y = (positionM.Y - minM.Y) / sizeM.Y;
        double z = (positionM.Z - minM.Z) / sizeM.Z;
        double t = (simTimeS - startS) / durationS;
        if (x <= 0 || x >= 1 || y <= 0 || y >= 1 || z <= 0 || z >= 1 || t <= 0 || t >= 1)
        {
            return default;
        }

        double weight = Taper(x) * Taper(y) * Taper(z) * Taper(t) * Math.Sin(Math.Tau * (x + y + z + t) + phase);
        return new Vec3d(weight * amplitudeMps.X, weight * amplitudeMps.Y, weight * amplitudeMps.Z);
    }

    private static double Taper(double fraction) => 2 * Math.Min(fraction, 1 - fraction);
}

public sealed class AtmosphereService : IAtmosphereService
{
    private const double EarthRadiusM = 6_356_766;
    private const double GasConstant = 287.05287;
    private const double Gravity = 9.80665;
    private const double SeaLevelK = 288.15;
    private const double SeaLevelPa = 101325;
    private const double LapseRate = 0.0065;
    private const double TropopauseM = 11000;
    private const double CeilingM = 20000;
    private const double CeilingGeometricM = EarthRadiusM * CeilingM / (EarthRadiusM - CeilingM);
    private static readonly double TropopauseK = SeaLevelK - LapseRate * TropopauseM;
    private static readonly double TropopausePa = TropospherePressure(TropopauseK);
    private readonly double originAltitudeM;
    private readonly WindKnot[] knots;
    private readonly GustField? gust;

    public AtmosphereService(double originAltitudeM, ReadOnlySpan<WindKnot> knots, GustField? gust = null)
    {
        if (!double.IsFinite(originAltitudeM))
        {
            throw new ArgumentOutOfRangeException(nameof(originAltitudeM));
        }

        this.originAltitudeM = originAltitudeM;
        this.knots = knots.ToArray();
        this.gust = gust;
        Vec3d amplitude = gust?.AmplitudeMps ?? default;
        double previous = -1;
        foreach (WindKnot knot in this.knots)
        {
            Vec3d wind = knot.VelocityMps;
            if (!(knot.AltitudeM > previous && knot.AltitudeM <= CeilingM) || knot.AltitudeM < 0 ||
                !double.IsFinite(Math.Abs(wind.X) + Math.Abs(amplitude.X)) ||
                !double.IsFinite(Math.Abs(wind.Y) + Math.Abs(amplitude.Y)) ||
                !double.IsFinite(Math.Abs(wind.Z) + Math.Abs(amplitude.Z)))
            {
                throw new ArgumentException("Wind knots must be finite, ordered, and within the model bounds.", nameof(knots));
            }

            previous = knot.AltitudeM;
        }
    }

    public double GeometricAltitudeM(Vec3d positionM) => originAltitudeM + positionM.Z;

    public AtmosphereSample Sample(Vec3d positionM, double simTimeS)
    {
        if (!IsFinite(positionM))
        {
            throw new ArgumentOutOfRangeException(nameof(positionM));
        }

        if (!double.IsFinite(simTimeS) || simTimeS < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(simTimeS));
        }

        double geometricM = Math.Clamp(originAltitudeM + positionM.Z, 0, CeilingGeometricM);
        double altitudeM = Math.Min(CeilingM, EarthRadiusM * geometricM / (EarthRadiusM + geometricM));
        double temperatureK = SeaLevelK - LapseRate * Math.Min(altitudeM, TropopauseM);
        double pressurePa = altitudeM <= TropopauseM
            ? TropospherePressure(temperatureK)
            : TropopausePa * Math.Exp(-Gravity * (altitudeM - TropopauseM) / (GasConstant * TropopauseK));
        Vec3d wind = SampleWind(altitudeM);
        Vec3d gustWind = gust?.Sample(positionM, simTimeS) ?? default;

        return new AtmosphereSample
        {
            TemperatureK = temperatureK,
            PressurePa = pressurePa,
            DensityKgM3 = pressurePa / (GasConstant * temperatureK),
            SpeedOfSoundMps = Math.Sqrt(1.4 * GasConstant * temperatureK),
            WindMps = new Vec3d(wind.X + gustWind.X, wind.Y + gustWind.Y, wind.Z + gustWind.Z)
        };
    }

    internal static bool IsFinite(Vec3d value) =>
        double.IsFinite(value.X) && double.IsFinite(value.Y) && double.IsFinite(value.Z);

    private static double TropospherePressure(double temperatureK) =>
        SeaLevelPa * Math.Pow(temperatureK / SeaLevelK, Gravity / (GasConstant * LapseRate));

    private Vec3d SampleWind(double altitudeM)
    {
        if (knots.Length == 0)
        {
            return default;
        }

        for (int i = 1; i < knots.Length; i++)
        {
            WindKnot upper = knots[i];
            if (altitudeM < upper.AltitudeM)
            {
                WindKnot lower = knots[i - 1];
                double t = Math.Max(0, (altitudeM - lower.AltitudeM) / (upper.AltitudeM - lower.AltitudeM));
                return new Vec3d(
                    double.Lerp(lower.VelocityMps.X, upper.VelocityMps.X, t),
                    double.Lerp(lower.VelocityMps.Y, upper.VelocityMps.Y, t),
                    double.Lerp(lower.VelocityMps.Z, upper.VelocityMps.Z, t));
            }
        }

        return knots[^1].VelocityMps;
    }
}
