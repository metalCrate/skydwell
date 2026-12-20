using System;
using SimCore.Contracts;

namespace SimCore;

/// <summary>
/// Immutable EO/IR environment shared by every optical link in one scene: standard
/// atmosphere for geometric altitude, optional terrain and 3-D cloud field, surface and
/// sky radiometry, sun direction/irradiance, and the Blinn-Phong glint calibration.
/// </summary>
public sealed class OpticalEnvironment
{
    public IAtmosphereService? Atmosphere { get; init; }
    public ITerrainService? Terrain { get; init; }
    public CloudVolumeField? Clouds { get; init; }

    public double VisibilityKm { get; init; } = 23.0;
    public double WaterVaporDensityGm3 { get; init; } = 7.5;
    public Vec3d SunDirectionWorld { get; init; } = new(0.0, 0.0, 1.0);
    public double BackgroundMaxRangeM { get; init; } = 300_000.0;
    public double AtmosphereEffectiveTemperatureK { get; init; } = 260.0;

    public double TerrainTemperatureK { get; init; } = 290.0;
    public double WaterTemperatureK { get; init; } = 288.0;
    public double CloudTemperatureK { get; init; } = 265.0;
    public double TerrainEmissivity { get; init; } = 0.90;
    public double WaterEmissivity { get; init; } = 0.96;
    public double CloudEmissivity { get; init; } = 0.95;

    public double WaterSpecularReflectivityLin { get; init; } = 0.004;
    public double CloudSpecularReflectivityLin { get; init; } = 0.03;
    public double WaterGlintExponentCalm { get; init; } = 150.0;
    public double WaterGlintExponentModerate { get; init; } = 90.0;
    public double WaterGlintExponentRough { get; init; } = 40.0;
    public double CloudGlintExponent { get; init; } = 12.0;

    public double SunUvcIrradianceWm2 { get; init; }
    public double SunNearUvIrradianceWm2 { get; init; } = 120.0;
    public double SunSwirIrradianceWm2 { get; init; } = 250.0;
    public double SunMwirContIrradianceWm2 { get; init; } = 60.0;
    public double SunMwirPlumeIrradianceWm2 { get; init; } = 5.0;
    public double SunLwirIrradianceWm2 { get; init; }
}

/// <summary>
/// One shared zero-allocation optical path integrator for every EO/IR link. It applies the
/// geometric Earth horizon (R = 6,371 km) and optical terrain LOS, clear-air slant
/// transmittance (Beer-Lambert continuum bands, two-term CO2 core/wing MWIR_Plume, H2O
/// continuum LWIR), the 100 m cloud LWC raymarch, two-layer radiative transfer with true
/// background ray termination (sky zenith profile, sunlit cloud deck, terrain/water with
/// Blinn-Phong glint, or Earth limb; never a los.Z &lt; 0 heuristic), signed contrast
/// irradiance, pixel background irradiance, and the standard two-colour ratio helper.
/// </summary>
public static class OpticalPathIntegrator
{
    public const double TwoColorNoiseFloorWm2 = 1e-18;
    public const double PlumeCoreWeight = 0.65;
    public const double PlumeCoreExtinctionPerKm = 4.5;
    public const double PlumeWingExtinctionPerKm = 0.12;
    public const double PlumeGasScaleHeightM = 7_500.0;
    public const double WaterVaporScaleHeightM = 2_000.0;
    public const double GasScaleHeightM = 7_500.0;
    public const double AerosolScaleHeightM = 1_500.0;
    public const double ReferenceVisibilityKm = 23.0;
    public const double ReferenceWaterVaporDensityGm3 = 7.5;
    public const double SunPathTopAltitudeM = 30_000.0;
    public const double OpaqueOpticalDepth = 60.0;

    private readonly struct BandExtinction
    {
        public BandExtinction(double h2oPerKm, double gasPerKm, double aerosolPerKm)
        {
            H2OPerKm = h2oPerKm;
            GasPerKm = gasPerKm;
            AerosolPerKm = aerosolPerKm;
        }

        public double H2OPerKm { get; }
        public double GasPerKm { get; }
        public double AerosolPerKm { get; }
    }

    private readonly struct BackgroundGeometry
    {
        public BackgroundGeometry(BackgroundKind kind, double distanceM, Vec3d positionM, Vec3d normal, SurfaceMaterialId materialId)
        {
            Kind = kind;
            DistanceM = distanceM;
            PositionM = positionM;
            Normal = normal;
            MaterialId = materialId;
        }

        public BackgroundKind Kind { get; }
        public double DistanceM { get; }
        public Vec3d PositionM { get; }
        public Vec3d Normal { get; }
        public SurfaceMaterialId MaterialId { get; }
    }

    /// <summary>
    /// Evaluates one optical link. <c>environment</c> and <c>request</c> must be valid;
    /// invalid/nonfinite inputs throw <see cref="ArgumentOutOfRangeException"/>.
    /// </summary>
    public static OpticalPathResult Evaluate(in OpticalEnvironment environment, in OpticalPathRequest request)
    {
        ArgumentNullException.ThrowIfNull(environment);

        ValidateEnvironment(environment);
        ValidateRequest(in request);

        Vec3d fromM = request.FromM;
        Vec3d toM = request.ToM;
        double dx = toM.X - fromM.X;
        double dy = toM.Y - fromM.Y;
        double dz = toM.Z - fromM.Z;
        double rangeM = Math.Sqrt((dx * dx) + (dy * dy) + (dz * dz));
        if (!double.IsFinite(rangeM))
        {
            throw new ArgumentOutOfRangeException(nameof(request), "Optical path endpoints must produce a finite range.");
        }

        double hFromM = Math.Max(0.0, environment.Atmosphere!.GeometricAltitudeM(fromM));
        double hToM = Math.Max(0.0, environment.Atmosphere.GeometricAltitudeM(toM));
        if (!double.IsFinite(hFromM) || !double.IsFinite(hToM))
        {
            throw new ArgumentOutOfRangeException(nameof(request), "Geometric altitudes must be finite.");
        }

        double horizonLimitM = OpticalMath.ComputeOpticalHorizonM(hFromM, hToM);
        if (rangeM <= 0.0)
        {
            SpectralBandValues unitTau = default;
            for (int bandIndex = 0; bandIndex < SpectralBands.Count; bandIndex++)
            {
                if (SpectralBands.Includes(request.Bands, (SpectralBand)bandIndex))
                {
                    unitTau[bandIndex] = 1.0;
                }
            }

            return new OpticalPathResult
            {
                EvaluatedBands = request.Bands,
                Obstruction = OpticalObstruction.None,
                Background = BackgroundKind.None,
                RangeM = 0.0,
                HorizonLimitM = horizonLimitM,
                BackgroundRangeM = 0.0,
                CloudOpticalDepth = 0.0,
                TransmittanceLin = unitTau,
            };
        }

        if (rangeM > horizonLimitM)
        {
            return new OpticalPathResult
            {
                EvaluatedBands = request.Bands,
                Obstruction = OpticalObstruction.Horizon,
                Background = BackgroundKind.None,
                RangeM = rangeM,
                HorizonLimitM = horizonLimitM,
            };
        }

        if (environment.Terrain is not null)
        {
            TerrainRayHit terrainLos = environment.Terrain.RaycastLos(fromM, toM, HorizonModel.OpticalGeometric);
            if (terrainLos.Occluded)
            {
                return new OpticalPathResult
                {
                    EvaluatedBands = request.Bands,
                    Obstruction = OpticalObstruction.Terrain,
                    Background = BackgroundKind.None,
                    RangeM = rangeM,
                    HorizonLimitM = horizonLimitM,
                };
            }
        }

        Vec3d u = new(dx / rangeM, dy / rangeM, dz / rangeM);
        Vec3d sunDir = NormalizeOrDefault(environment.SunDirectionWorld, new Vec3d(0.0, 0.0, 1.0));
        double daylight = SmoothStep(-0.08, 0.10, sunDir.Z);
        double ifov = request.IfovRad;
        double omegaIfov = ifov * ifov;
        double targetAreaM2 = request.Target.ProjectedAreaM2;
        BackgroundGeometry backgroundGeometry = ResolveBackground(environment, toM, u, hToM);
        double rangeSquared = rangeM * rangeM;

        SpectralBandValues transmittance = default;
        SpectralBandValues pathRadiance = default;
        SpectralBandValues backgroundRadiance = default;
        SpectralBandValues contrastIrradiance = default;
        SpectralBandValues pixelBackground = default;
        double maxCloudDepth = 0.0;
        double backgroundRangeM = 0.0;
        for (int bandIndex = 0; bandIndex < SpectralBands.Count; bandIndex++)
        {
            var band = (SpectralBand)bandIndex;
            if (!SpectralBands.Includes(request.Bands, band))
            {
                continue;
            }

            double tauClear = ComputeClearAirTransmittanceCore(band, hFromM, hToM, rangeM, environment);
            double cloudDepth = environment.Clouds is null ? 0.0 : environment.Clouds.ComputeOpticalDepth(fromM, toM, band);
            if (cloudDepth > maxCloudDepth)
            {
                maxCloudDepth = cloudDepth;
            }

            double tauCloud = Math.Exp(-cloudDepth);
            double tauR = tauClear * tauCloud;
            double tauSunAtTarget = daylight > 0.0 ? ComputeSunTransmittanceCore(band, toM, sunDir, environment) : 0.0;
            double clearForeground = ClearForegroundRadiance(band, daylight, environment);
            double pathRadianceBand = ((1.0 - tauCloud) * CloudBulkRadiance(band, tauSunAtTarget, sunDir, daylight, environment)) +
                (tauCloud * (1.0 - tauClear) * clearForeground);

            double backgroundBand;
            switch (backgroundGeometry.Kind)
            {
                case BackgroundKind.Sky:
                    backgroundBand = SkyRadiance(band, u.Z, daylight);
                    break;
                case BackgroundKind.CloudDeck:
                    {
                        double tauBg = backgroundGeometry.DistanceM > 0.0
                            ? ClearAirBetweenSurfaceAndTarget(band, hToM, u.Z, backgroundGeometry.DistanceM, environment)
                            : 1.0;
                        double cloudSurface = CloudSurfaceRadiance(band, backgroundGeometry, fromM, sunDir, daylight, environment);
                        backgroundBand = (tauBg * cloudSurface) + ((1.0 - tauBg) * clearForeground);
                        if (backgroundRangeM == 0.0)
                        {
                            backgroundRangeM = backgroundGeometry.DistanceM;
                        }

                        break;
                    }

                case BackgroundKind.Terrain:
                case BackgroundKind.Water:
                case BackgroundKind.EarthLimb:
                    {
                        double tauBg = ClearAirBetweenSurfaceAndTarget(band, hToM, u.Z, backgroundGeometry.DistanceM, environment);
                        double terrainSurface = TerrainSurfaceRadiance(band, backgroundGeometry, fromM, sunDir, daylight, environment);
                        backgroundBand = (tauBg * terrainSurface) + ((1.0 - tauBg) * clearForeground);
                        if (backgroundRangeM == 0.0)
                        {
                            backgroundRangeM = backgroundGeometry.DistanceM;
                        }

                        break;
                    }

                default:
                    backgroundBand = 0.0;
                    break;
            }

            double targetIntensityWsr = request.Target.GetIntensityWsr(band);
            double contrast = tauR * (targetIntensityWsr - (backgroundBand * targetAreaM2)) / rangeSquared;
            double loopPixelBackground = ((tauR * backgroundBand) + pathRadianceBand) * omegaIfov;
            transmittance[bandIndex] = tauR;
            pathRadiance[bandIndex] = pathRadianceBand;
            backgroundRadiance[bandIndex] = backgroundBand;
            contrastIrradiance[bandIndex] = contrast;
            pixelBackground[bandIndex] = loopPixelBackground;
        }

        return new OpticalPathResult
        {
            EvaluatedBands = request.Bands,
            Obstruction = OpticalObstruction.None,
            Background = backgroundGeometry.Kind,
            RangeM = rangeM,
            HorizonLimitM = horizonLimitM,
            BackgroundRangeM = backgroundRangeM,
            CloudOpticalDepth = maxCloudDepth,
            TransmittanceLin = transmittance,
            PathRadianceWm2Sr = pathRadiance,
            BackgroundRadianceWm2Sr = backgroundRadiance,
            SignedContrastIrradianceWm2 = contrastIrradiance,
            BackgroundPixelIrradianceWm2 = pixelBackground,
        };
    }

    /// <summary>
    /// Fraction of the solar disk irradiance transmitted along the ray from
    /// <paramref name="observerPositionM"/> toward the environment sun, including clear-air
    /// slant extinction, cloud optical depth along that same ray and terrain occlusion.
    /// Returns zero when the sun is at or below the horizon, or when terrain blocks the
    /// solar ray; a cloud deck between the observer and the sun therefore extinguishes
    /// the solar contribution instead of leaving the raw top-of-atmosphere irradiance.
    /// Intended for sensors (IR seeker sun exclusion) that must attenuate the environment
    /// solar irradiance by the same physical path used for other optical links.
    /// </summary>
    public static double ComputeSunTransmittance(
        SpectralBand band,
        Vec3d observerPositionM,
        in OpticalEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        SpectralBands.Validate(band);
        if (!IsFinite(observerPositionM))
        {
            throw new ArgumentOutOfRangeException(nameof(observerPositionM), "Observer position must be finite.");
        }

        Vec3d sunDir = NormalizeOrDefault(environment.SunDirectionWorld, new Vec3d(0.0, 0.0, 1.0));
        if (!(sunDir.Z > 0.0))
        {
            // No direct sun reaches the observer from at/below the horizon; this holds even for
            // an environment without an atmosphere, so the documented zero return takes
            // precedence over the atmospheric precondition used only for an above-horizon ray.
            return 0.0;
        }

        if (environment.Atmosphere is null)
        {
            throw new ArgumentException("OpticalEnvironment.Atmosphere is required.", nameof(environment));
        }

        ValidateEnvironment(environment);
        double hObserverM = Math.Max(0.0, environment.Atmosphere.GeometricAltitudeM(observerPositionM));
        if (hObserverM >= SunPathTopAltitudeM)
        {
            return 1.0;
        }

        Vec3d solarRayEndM = ComputeSolarRayEndpoint(observerPositionM, in environment, out double pathM);
        double hTopM = Math.Min(SunPathTopAltitudeM, hObserverM + (pathM * sunDir.Z));

        if (environment.Terrain is not null)
        {
            TerrainRayHit terrainLos = environment.Terrain.RaycastLos(observerPositionM, solarRayEndM, HorizonModel.OpticalGeometric);
            if (terrainLos.Occluded)
            {
                return 0.0;
            }
        }

        double tauClear = ComputeClearAirTransmittanceCore(band, hObserverM, hTopM, pathM, environment);
        double cloudDepth = environment.Clouds is null ? 0.0 : environment.Clouds.ComputeOpticalDepth(observerPositionM, solarRayEndM, band);
        if (!double.IsFinite(cloudDepth) || cloudDepth < 0.0)
        {
            cloudDepth = 0.0;
        }

        // A dense cumulus deck reaches the raymarcher's opacity early-exit depth (one full
        // 100 m step at tau >= 7 in the radiometric bands); like the DIRCM link budget, such
        // a deck is treated as opaque to direct solar irradiance rather than passing the
        // ~1e-3 residual of the top-of-atmosphere flux.
        if (cloudDepth >= CloudVolumeField.EarlyExitOpticalDepth)
        {
            return 0.0;
        }

        double tau = tauClear * Math.Exp(-cloudDepth);
        if (!double.IsFinite(tau) || tau < 0.0)
        {
            return 0.0;
        }

        return tau > 1.0 ? 1.0 : tau;
    }

    /// <summary>
    /// World-space endpoint of the direct solar ray used by
    /// <see cref="ComputeSunTransmittance"/>: the observer position advanced along the unit
    /// sun direction to the top of the modelled solar path (30 km geometric altitude, with
    /// the same slant-path clamp as the transmittance helper). <paramref name="pathM"/> is
    /// the returned geometric ray length in metres. When the sun is at/below the horizon or
    /// the observer is already at/above the path top, the observer position is returned with
    /// <paramref name="pathM"/> = 0. A solar-disk primitive placed at this endpoint traverses
    /// the full cloud, terrain and clear-air solar path when evaluated through
    /// <see cref="Evaluate"/>.
    /// </summary>
    public static Vec3d ComputeSolarRayEndpoint(
        Vec3d observerPositionM,
        in OpticalEnvironment environment,
        out double pathM)
    {
        ArgumentNullException.ThrowIfNull(environment);
        if (environment.Atmosphere is null)
        {
            throw new ArgumentException("OpticalEnvironment.Atmosphere is required.", nameof(environment));
        }

        ValidateEnvironment(environment);
        if (!IsFinite(observerPositionM))
        {
            throw new ArgumentOutOfRangeException(nameof(observerPositionM), "Observer position must be finite.");
        }

        Vec3d sunDir = NormalizeOrDefault(environment.SunDirectionWorld, new Vec3d(0.0, 0.0, 1.0));
        double hObserverM = Math.Max(0.0, environment.Atmosphere.GeometricAltitudeM(observerPositionM));
        if (!(sunDir.Z > 0.0) || hObserverM >= SunPathTopAltitudeM)
        {
            pathM = 0.0;
            return new Vec3d(observerPositionM.X, observerPositionM.Y, observerPositionM.Z);
        }

        pathM = Math.Clamp((SunPathTopAltitudeM - hObserverM) / sunDir.Z, 1_000.0, 600_000.0);
        return new Vec3d(
            observerPositionM.X + (sunDir.X * pathM),
            observerPositionM.Y + (sunDir.Y * pathM),
            observerPositionM.Z + (sunDir.Z * pathM));
    }

    /// <summary>
    /// Clear-air slant transmittance for one band between two geometric altitudes (metres
    /// above mean sea level) over a path length in metres. MWIR_Plume uses the two-term
    /// CO2 core/wing law; all other bands are Beer-Lambert with H2O, well-mixed gas and
    /// visibility-scaled aerosol terms. Cloud extinction is not included.
    /// </summary>
    public static double ComputeClearAirTransmittance(
        SpectralBand band,
        double geometricAltitudeFromM,
        double geometricAltitudeToM,
        double rangeM,
        OpticalEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(environment);

        ValidateEnvironment(environment);
        SpectralBands.Validate(band);
        if (!double.IsFinite(geometricAltitudeFromM) || !double.IsFinite(geometricAltitudeToM) || geometricAltitudeFromM < 0.0 || geometricAltitudeToM < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(geometricAltitudeFromM), "Geometric altitudes must be finite and nonnegative.");
        }

        if (!double.IsFinite(rangeM) || rangeM < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(rangeM));
        }

        return ComputeClearAirTransmittanceCore(band, geometricAltitudeFromM, geometricAltitudeToM, rangeM, environment);
    }

    /// <summary>Standard two-colour ratio R = E_MWIR / max(E_SWIR, epsilon_noise). Signed contrast values are passed through unchanged.</summary>
    public static double ComputeTwoColorRatio(double mwirIrradianceWm2, double swirIrradianceWm2, double epsilonNoiseWm2 = TwoColorNoiseFloorWm2)
    {
        if (!double.IsFinite(mwirIrradianceWm2) || !double.IsFinite(swirIrradianceWm2))
        {
            throw new ArgumentOutOfRangeException(nameof(mwirIrradianceWm2), "Two-colour irradiances must be finite.");
        }

        if (!double.IsFinite(epsilonNoiseWm2) || epsilonNoiseWm2 <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(epsilonNoiseWm2), "Two-colour noise floor must be finite and positive.");
        }

        return mwirIrradianceWm2 / Math.Max(swirIrradianceWm2, epsilonNoiseWm2);
    }

    /// <summary>Two-colour ratio using summed MWIR_Cont + MWIR_Plume contrast irradiance over SWIR contrast irradiance.</summary>
    public static double ComputeTwoColorRatio(in OpticalPathResult result, double epsilonNoiseWm2 = TwoColorNoiseFloorWm2)
    {
        double mwir = result.GetSignedContrastIrradianceWm2(SpectralBand.MwirCont) +
            result.GetSignedContrastIrradianceWm2(SpectralBand.MwirPlume);
        double swir = result.GetSignedContrastIrradianceWm2(SpectralBand.Swir);
        return ComputeTwoColorRatio(mwir, swir, epsilonNoiseWm2);
    }

    private static void ValidateEnvironment(OpticalEnvironment environment)
    {
        if (environment.Atmosphere is null)
        {
            throw new ArgumentException("OpticalEnvironment.Atmosphere is required.", nameof(environment));
        }

        if (!double.IsFinite(environment.VisibilityKm) || environment.VisibilityKm <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(environment), "Visibility must be finite and positive.");
        }

        if (!double.IsFinite(environment.WaterVaporDensityGm3) || environment.WaterVaporDensityGm3 < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(environment), "Water vapour density must be finite and nonnegative.");
        }

        if (!IsFinite(environment.SunDirectionWorld) || !double.IsFinite(environment.BackgroundMaxRangeM) || environment.BackgroundMaxRangeM <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(environment), "Sun direction and background range must be finite and valid.");
        }

        if (!Positive(environment.AtmosphereEffectiveTemperatureK) || !Positive(environment.TerrainTemperatureK) ||
            !Positive(environment.WaterTemperatureK) || !Positive(environment.CloudTemperatureK))
        {
            throw new ArgumentOutOfRangeException(nameof(environment), "Radiometric temperatures must be finite and positive.");
        }

        if (!UnitInterval(environment.TerrainEmissivity) || !UnitInterval(environment.WaterEmissivity) || !UnitInterval(environment.CloudEmissivity) ||
            !NonNegative(environment.WaterSpecularReflectivityLin) || !NonNegative(environment.CloudSpecularReflectivityLin) ||
            !Positive(environment.WaterGlintExponentCalm) || !Positive(environment.WaterGlintExponentModerate) ||
            !Positive(environment.WaterGlintExponentRough) || !Positive(environment.CloudGlintExponent))
        {
            throw new ArgumentOutOfRangeException(nameof(environment), "Surface/cloud emissivity, reflectivity and glint exponents are invalid.");
        }

        if (!NonNegative(environment.SunUvcIrradianceWm2) || !NonNegative(environment.SunNearUvIrradianceWm2) ||
            !NonNegative(environment.SunSwirIrradianceWm2) || !NonNegative(environment.SunMwirContIrradianceWm2) ||
            !NonNegative(environment.SunMwirPlumeIrradianceWm2) || !NonNegative(environment.SunLwirIrradianceWm2))
        {
            throw new ArgumentOutOfRangeException(nameof(environment), "Solar band irradiances must be finite and nonnegative.");
        }
    }

    private static void ValidateRequest(in OpticalPathRequest request)
    {
        SpectralBands.Validate(request.Bands);
        if (!IsFinite(request.FromM) || !IsFinite(request.ToM))
        {
            throw new ArgumentOutOfRangeException(nameof(request), "Optical path endpoints must be finite.");
        }

        if (!double.IsFinite(request.IfovRad) || request.IfovRad < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "Sensor IFOV must be finite and nonnegative.");
        }

        if (!double.IsFinite(request.Target.ProjectedAreaM2) || request.Target.ProjectedAreaM2 < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "Target projected area must be finite and nonnegative.");
        }

        for (int bandIndex = 0; bandIndex < SpectralBands.Count; bandIndex++)
        {
            if (!SpectralBands.Includes(request.Bands, (SpectralBand)bandIndex))
            {
                continue;
            }

            double intensity = request.Target.GetIntensityWsr((SpectralBand)bandIndex);
            if (!double.IsFinite(intensity) || intensity < 0.0)
            {
                throw new ArgumentOutOfRangeException(nameof(request), "Target band intensities must be finite and nonnegative.");
            }
        }
    }

    private static double ComputeClearAirTransmittanceCore(
        SpectralBand band,
        double hFromM,
        double hToM,
        double rangeM,
        OpticalEnvironment environment)
    {
        if (rangeM <= 0.0)
        {
            return 1.0;
        }

        double h1 = Math.Max(0.0, hFromM);
        double h2 = Math.Max(0.0, hToM);
        BandExtinction coefficients = ExtinctionCoefficients(band);
        double humidityRatio = environment.WaterVaporDensityGm3 / ReferenceWaterVaporDensityGm3;
        double humidityScale = band is SpectralBand.Lwir or SpectralBand.Laser10600
            ? Math.Pow(humidityRatio, 1.5)
            : humidityRatio;
        double aerosolScale = ReferenceVisibilityKm / environment.VisibilityKm;
        double h2oTau = coefficients.H2OPerKm * humidityScale * SlantColumnKm(h1, h2, rangeM, WaterVaporScaleHeightM);
        double aerosolTau = coefficients.AerosolPerKm * aerosolScale * SlantColumnKm(h1, h2, rangeM, AerosolScaleHeightM);
        if (band == SpectralBand.MwirPlume)
        {
            double co2ColumnKm = SlantColumnKm(h1, h2, rangeM, PlumeGasScaleHeightM);
            double core = Math.Exp(-PlumeCoreExtinctionPerKm * co2ColumnKm);
            double wing = Math.Exp(-PlumeWingExtinctionPerKm * co2ColumnKm);
            double shape = (PlumeCoreWeight * core) + ((1.0 - PlumeCoreWeight) * wing);
            return shape * Math.Exp(-(h2oTau + aerosolTau));
        }

        double gasTau = coefficients.GasPerKm * SlantColumnKm(h1, h2, rangeM, GasScaleHeightM);
        double tau = h2oTau + gasTau + aerosolTau;
        return Math.Exp(-tau);
    }

    private static double SlantColumnKm(double h1M, double h2M, double rangeM, double scaleHeightM)
    {
        double rangeKm = rangeM / 1000.0;
        double deltaM = h2M - h1M;
        if (Math.Abs(deltaM) < 1e-6)
        {
            double exponent = -h1M / scaleHeightM;
            if (exponent < -700.0)
            {
                return 0.0;
            }

            return rangeKm * Math.Exp(exponent);
        }

        double e1 = Math.Exp(-h1M / scaleHeightM);
        double e2 = Math.Exp(-h2M / scaleHeightM);
        double factor = deltaM / scaleHeightM;
        if (Math.Abs(factor) < 1e-9)
        {
            return rangeKm * e1;
        }

        return rangeKm * (e1 - e2) / factor;
    }

    private static BandExtinction ExtinctionCoefficients(SpectralBand band) => band switch
    {
        SpectralBand.Uvc => new BandExtinction(0.01, 0.45, 0.35),
        SpectralBand.NearUv => new BandExtinction(0.0, 0.08, 0.25),
        SpectralBand.Swir => new BandExtinction(0.08, 0.02, 0.09),
        SpectralBand.MwirCont => new BandExtinction(0.06, 0.05, 0.04),
        SpectralBand.MwirPlume => new BandExtinction(0.06, 0.0, 0.04),
        SpectralBand.Lwir => new BandExtinction(0.12, 0.01, 0.02),
        SpectralBand.Laser1064 => new BandExtinction(0.04, 0.04, 0.10),
        SpectralBand.Laser1540 => new BandExtinction(0.10, 0.02, 0.07),
        SpectralBand.Laser10600 => new BandExtinction(0.12, 0.01, 0.02),
        _ => throw new ArgumentOutOfRangeException(nameof(band)),
    };

    private static BackgroundGeometry ResolveBackground(
        OpticalEnvironment environment,
        Vec3d toM,
        Vec3d u,
        double hToM)
    {
        double maxDistanceM = environment.BackgroundMaxRangeM;
        double earthHitM = EarthIntersectionDistanceM(hToM, u);
        if (double.IsFinite(earthHitM) && earthHitM < maxDistanceM)
        {
            maxDistanceM = earthHitM;
        }

        BackgroundKind bestKind = BackgroundKind.Sky;
        double bestDistance = double.PositiveInfinity;
        Vec3d bestPosition = toM;
        Vec3d bestNormal = new(0.0, 0.0, 1.0);
        SurfaceMaterialId bestMaterial = SurfaceMaterialId.Grassland;

        if (environment.Terrain is not null &&
            TryTerrainBackgroundHit(environment.Terrain, toM, u, maxDistanceM, out Vec3d terrainPos, out Vec3d terrainNormal, out double terrainDistance, out SurfaceMaterialId material) &&
            terrainDistance < bestDistance)
        {
            bestKind = IsWater(material) ? BackgroundKind.Water : BackgroundKind.Terrain;
            bestDistance = terrainDistance;
            bestPosition = terrainPos;
            bestNormal = NormalizeOrDefault(terrainNormal, new Vec3d(0.0, 0.0, 1.0));
            bestMaterial = material;
        }

        if (environment.Clouds is not null &&
            environment.Clouds.TryFindFirstCloudEntry(toM, u, maxDistanceM, out double cloudDistance) &&
            cloudDistance < bestDistance)
        {
            bestKind = BackgroundKind.CloudDeck;
            bestDistance = cloudDistance;
            bestPosition = new Vec3d(toM.X + (u.X * cloudDistance), toM.Y + (u.Y * cloudDistance), toM.Z + (u.Z * cloudDistance));
            bestNormal = new Vec3d(0.0, 0.0, 1.0);
            bestMaterial = SurfaceMaterialId.Grassland;
        }

        if (bestKind == BackgroundKind.Sky && double.IsFinite(earthHitM) && earthHitM <= maxDistanceM + 1e-6)
        {
            bestKind = BackgroundKind.EarthLimb;
            bestPosition = new Vec3d(toM.X + (u.X * earthHitM), toM.Y + (u.Y * earthHitM), toM.Z + (u.Z * earthHitM));
            bestNormal = new Vec3d(-u.X, -u.Y, -u.Z);
            bestDistance = earthHitM;
        }

        if (double.IsPositiveInfinity(bestDistance))
        {
            return new BackgroundGeometry(BackgroundKind.Sky, 0.0, toM, new Vec3d(0.0, 0.0, 1.0), SurfaceMaterialId.Grassland);
        }

        return new BackgroundGeometry(bestKind, bestDistance, bestPosition, bestNormal, bestMaterial);
    }

    private static bool TryTerrainBackgroundHit(
        ITerrainService terrain,
        Vec3d toM,
        Vec3d u,
        double maxDistanceM,
        out Vec3d hitPos,
        out Vec3d hitNormal,
        out double hitDistanceM,
        out SurfaceMaterialId material)
    {
        hitPos = default;
        hitNormal = default;
        hitDistanceM = 0.0;
        material = SurfaceMaterialId.Grassland;
        if (terrain is PlanarTerrainService planar)
        {
            TerrainBounds bounds = planar.Bounds;
            if (!RayAabbRange2D(toM.X, toM.Y, u.X, u.Y, bounds.MinXM, bounds.MaxXM, bounds.MinYM, bounds.MaxYM, out double tEnter, out double tExit))
            {
                return false;
            }

            double startT = Math.Max(0.0, tEnter);
            double endT = Math.Min(maxDistanceM, tExit);
            if (!(endT > startT) || endT <= 0.0)
            {
                return false;
            }

            // Straight ray over the curved optical Earth: its altitude above the curved datum
            // grows as the square of horizontal distance travelled, h^2 * t^2 / (2 R), where
            // h^2 = u.X^2 + u.Y^2. The planar terrain height is linear in x,y, hence linear in t
            // over the clipped [startT, endT] interval, so clearance is one quadratic in t:
            //     clearance(t) = a t^2 + b t + c = z_ray(t) - Height(x(t), y(t)).
            // Solve that clearance directly rather than handing flat-projected endpoints to
            // PlanarTerrainService.RaycastLos, whose chord sag would otherwise be applied twice.
            double horizontalSpeedSquared = (u.X * u.X) + (u.Y * u.Y);
            double xStart = Math.Clamp(toM.X + (u.X * startT), bounds.MinXM, bounds.MaxXM);
            double yStart = Math.Clamp(toM.Y + (u.Y * startT), bounds.MinYM, bounds.MaxYM);
            double xEnd = Math.Clamp(toM.X + (u.X * endT), bounds.MinXM, bounds.MaxXM);
            double yEnd = Math.Clamp(toM.Y + (u.Y * endT), bounds.MinYM, bounds.MaxYM);
            double hStart = planar.SampleSurface(xStart, yStart).HeightM;
            double hEnd = planar.SampleSurface(xEnd, yEnd).HeightM;
            double interval = endT - startT;
            double heightSlope = (hEnd - hStart) / interval;
            double a = horizontalSpeedSquared / (2.0 * OpticalMath.OpticalEarthRadiusM);
            double b = u.Z - heightSlope;
            double c = toM.Z - hStart + (heightSlope * startT);
            double hitT;
            if (a == 0.0)
            {
                // Purely vertical ray over a horizontal plane footprint: clearance is linear.
                double startClearance = (b * startT) + c;
                if (startClearance <= 0.0)
                {
                    hitT = startT;
                }
                else
                {
                    if (!(b < 0.0))
                    {
                        return false;
                    }

                    double root = -c / b;
                    if (root < startT || root > endT)
                    {
                        return false;
                    }

                    hitT = root;
                }
            }
            else
            {
                double discriminant = (b * b) - (4.0 * a * c);
                if (discriminant < 0.0)
                {
                    return false;
                }

                double sqrtDiscriminant = Math.Sqrt(discriminant);
                // Stable quadratic roots: g(t) <= 0 exactly on [rootLow, rootHigh] (a > 0).
                double q = -0.5 * (b + (b >= 0.0 ? sqrtDiscriminant : -sqrtDiscriminant));
                double rootLow;
                double rootHigh;
                if (q == 0.0)
                {
                    rootLow = -b / (2.0 * a);
                    rootHigh = rootLow;
                }
                else
                {
                    rootLow = q / a;
                    rootHigh = c / q;
                    if (rootLow > rootHigh)
                    {
                        (rootLow, rootHigh) = (rootHigh, rootLow);
                    }
                }

                if (endT < rootLow || startT > rootHigh)
                {
                    return false;
                }

                hitT = Math.Max(startT, rootLow);
                if (hitT > endT)
                {
                    return false;
                }
            }

            double hitX = Math.Clamp(toM.X + (u.X * hitT), bounds.MinXM, bounds.MaxXM);
            double hitY = Math.Clamp(toM.Y + (u.Y * hitT), bounds.MinYM, bounds.MaxYM);
            SurfaceSample surface = planar.SampleSurface(hitX, hitY);
            hitPos = new Vec3d(hitX, hitY, surface.HeightM);
            hitNormal = surface.Normal;
            hitDistanceM = hitT;
            material = surface.MaterialId;
            return true;
        }

        // Generic terrain probes use the same curved ray: raise the far endpoint from the
        // tangent-frame height to its altitude above the curved datum so the service's chord
        // sag cancels and clearance matches z_ray(t) - Height(x(t), y(t)).
        double horizontalSpeed = Math.Sqrt((u.X * u.X) + (u.Y * u.Y));
        double probeHorizontalM = maxDistanceM * horizontalSpeed;
        double probeCurvatureM = (probeHorizontalM * probeHorizontalM) / (2.0 * OpticalMath.OpticalEarthRadiusM);
        var probeEnd = new Vec3d(
            toM.X + (u.X * maxDistanceM),
            toM.Y + (u.Y * maxDistanceM),
            toM.Z + (u.Z * maxDistanceM) + probeCurvatureM);
        TerrainRayHit genericHit = terrain.RaycastLos(toM, probeEnd, HorizonModel.OpticalGeometric);
        if (!genericHit.Occluded)
        {
            return false;
        }

        hitPos = genericHit.HitPosM;
        hitNormal = genericHit.HitNormal;
        double genericHorizontalSpeedSquared = horizontalSpeed * horizontalSpeed;
        if (genericHorizontalSpeedSquared > 1e-18)
        {
            // The hit x,y lie on the ray; recover its path parameter t from horizontal motion.
            // The curved endpoint makes the chord length slightly larger than t, so the
            // service's raw HitDistanceM is not the straight-ray distance for non-horizontal probes.
            double dx = genericHit.HitPosM.X - toM.X;
            double dy = genericHit.HitPosM.Y - toM.Y;
            double recoveredT = ((dx * u.X) + (dy * u.Y)) / genericHorizontalSpeedSquared;
            hitDistanceM = double.IsFinite(recoveredT) && recoveredT >= 0.0 && recoveredT <= maxDistanceM + 1.0
                ? recoveredT
                : genericHit.HitDistanceM;
        }
        else
        {
            hitDistanceM = genericHit.HitDistanceM;
        }

        material = genericHit.MaterialId;
        return true;
    }

    private static double EarthIntersectionDistanceM(double altitudeM, Vec3d u)
    {
        const double RadiusM = OpticalMath.OpticalEarthRadiusM;
        double r0 = RadiusM + Math.Max(0.0, altitudeM);
        double ur = u.Z;
        if (ur >= 0.0)
        {
            return double.PositiveInfinity;
        }

        double discriminant = (r0 * ur) * (r0 * ur) - ((r0 * r0) - (RadiusM * RadiusM));
        if (discriminant < 0.0)
        {
            return double.PositiveInfinity;
        }

        double distance = -(r0 * ur) - Math.Sqrt(discriminant);
        return distance > 0.0 ? distance : double.PositiveInfinity;
    }

    private static double ClearAirBetweenSurfaceAndTarget(SpectralBand band, double hToM, double uz, double distanceM, OpticalEnvironment environment)
    {
        if (distanceM <= 0.0)
        {
            return 1.0;
        }

        double hSurfaceM = Math.Max(0.0, hToM + (uz * distanceM));
        return ComputeClearAirTransmittanceCore(band, hToM, hSurfaceM, distanceM, environment);
    }

    private static double ComputeSunTransmittanceCore(SpectralBand band, Vec3d surfacePosM, Vec3d sunDir, OpticalEnvironment environment)
    {
        if (sunDir.Z <= 0.0)
        {
            return 0.0;
        }

        double hSurfaceM = Math.Max(0.0, environment.Atmosphere!.GeometricAltitudeM(surfacePosM));
        if (hSurfaceM >= SunPathTopAltitudeM)
        {
            return 1.0;
        }

        double pathM = (SunPathTopAltitudeM - hSurfaceM) / sunDir.Z;
        pathM = Math.Clamp(pathM, 1_000.0, 600_000.0);
        double hTopM = Math.Min(SunPathTopAltitudeM, hSurfaceM + (pathM * sunDir.Z));
        return ComputeClearAirTransmittanceCore(band, hSurfaceM, hTopM, pathM, environment);
    }

    private static double ClearForegroundRadiance(SpectralBand band, double daylight, OpticalEnvironment environment)
    {
        if (band == SpectralBand.Lwir)
        {
            return BlackbodyBandRadianceWm2Sr(band, environment.AtmosphereEffectiveTemperatureK);
        }

        return SkyRadiance(band, 0.0, daylight);
    }

    private static double SkyRadiance(SpectralBand band, double uz, double daylight)
    {
        double zenithDay;
        double zenithNight;
        double horizonDay;
        double horizonNight;
        switch (band)
        {
            case SpectralBand.Uvc:
                zenithDay = 1e-6;
                zenithNight = 0.0;
                horizonDay = 1e-4;
                horizonNight = 0.0;
                break;
            case SpectralBand.NearUv:
                zenithDay = 0.8;
                zenithNight = 0.0;
                horizonDay = 4.0;
                horizonNight = 0.0;
                break;
            case SpectralBand.Swir:
                zenithDay = 0.08;
                zenithNight = 0.015;
                horizonDay = 2.0;
                horizonNight = 0.12;
                break;
            case SpectralBand.MwirCont:
                zenithDay = 0.25;
                zenithNight = 0.15;
                horizonDay = 1.5;
                horizonNight = 0.8;
                break;
            case SpectralBand.MwirPlume:
                zenithDay = 0.07;
                zenithNight = 0.05;
                horizonDay = 0.8;
                horizonNight = 0.55;
                break;
            case SpectralBand.Lwir:
                zenithDay = 8.0;
                zenithNight = 8.0;
                horizonDay = 28.0;
                horizonNight = 28.0;
                break;
            default:
                return 0.0;
        }

        double zenith = zenithNight + (daylight * zenithDay);
        double horizon = horizonNight + (daylight * horizonDay);
        double cosZenith = Math.Clamp(uz, 0.0, 1.0);
        return zenith + ((horizon - zenith) * (1.0 - cosZenith));
    }

    private static double CloudBulkRadiance(SpectralBand band, double tauSun, Vec3d sunDir, double daylight, OpticalEnvironment environment)
    {
        double thermal = environment.CloudEmissivity * BlackbodyBandRadianceWm2Sr(band, environment.CloudTemperatureK);
        double albedo = CloudAlbedo(band);
        double sunCos = Math.Max(0.0, sunDir.Z);
        double solar = daylight * albedo * SunIrradiance(band, environment) * sunCos * tauSun / Math.PI;
        return thermal + solar;
    }

    private static double CloudSurfaceRadiance(
        SpectralBand band,
        in BackgroundGeometry background,
        Vec3d sensorPosM,
        Vec3d sunDir,
        double daylight,
        OpticalEnvironment environment)
    {
        double tauSun = daylight > 0.0 ? ComputeSunTransmittanceCore(band, background.PositionM, sunDir, environment) : 0.0;
        double bulk = CloudBulkRadiance(band, tauSun, sunDir, daylight, environment);
        double glint = ComputeSolarGlintRadiance(band, background.Normal, background.PositionM, sensorPosM, sunDir, daylight, environment, cloud: true, SurfaceMaterialId.Grassland);
        return bulk + glint;
    }

    private static double TerrainSurfaceRadiance(
        SpectralBand band,
        in BackgroundGeometry background,
        Vec3d sensorPosM,
        Vec3d sunDir,
        double daylight,
        OpticalEnvironment environment)
    {
        bool water = background.Kind == BackgroundKind.Water;
        bool earthLimb = background.Kind == BackgroundKind.EarthLimb;
        double temperatureK = water ? environment.WaterTemperatureK : environment.TerrainTemperatureK;
        double emissivity = water ? environment.WaterEmissivity : environment.TerrainEmissivity;
        double thermal = emissivity * BlackbodyBandRadianceWm2Sr(band, temperatureK);
        double tauSun = daylight > 0.0 ? ComputeSunTransmittanceCore(band, background.PositionM, sunDir, environment) : 0.0;
        double sunCos = Math.Max(0.0, Dot(background.Normal, sunDir));
        double albedo = SurfaceAlbedo(band, background.MaterialId, water, earthLimb);
        double solar = daylight * albedo * SunIrradiance(band, environment) * sunCos * tauSun / Math.PI;
        double glint = water
            ? ComputeSolarGlintRadiance(band, background.Normal, background.PositionM, sensorPosM, sunDir, daylight, environment, cloud: false, background.MaterialId)
            : 0.0;
        return thermal + solar + glint;
    }

    private static double ComputeSolarGlintRadiance(
        SpectralBand band,
        Vec3d normal,
        Vec3d surfacePosM,
        Vec3d sensorPosM,
        Vec3d sunDir,
        double daylight,
        OpticalEnvironment environment,
        bool cloud,
        SurfaceMaterialId materialId)
    {
        if (daylight <= 0.0 || sunDir.Z <= 0.0 || !SpectralBands.IsRadiometric(band))
        {
            return 0.0;
        }

        double sunIrradiance = SunIrradiance(band, environment);
        if (!(sunIrradiance > 0.0))
        {
            return 0.0;
        }

        double reflectivity = cloud ? environment.CloudSpecularReflectivityLin : environment.WaterSpecularReflectivityLin;
        if (!(reflectivity > 0.0))
        {
            return 0.0;
        }

        double exponent = cloud ? environment.CloudGlintExponent : WaterGlintExponent(materialId, environment);
        Vec3d viewRaw = new(sensorPosM.X - surfacePosM.X, sensorPosM.Y - surfacePosM.Y, sensorPosM.Z - surfacePosM.Z);
        Vec3d view = NormalizeOrDefault(viewRaw, default);
        if (view.X == 0.0 && view.Y == 0.0 && view.Z == 0.0)
        {
            return 0.0;
        }

        Vec3d halfRaw = new(sunDir.X + view.X, sunDir.Y + view.Y, sunDir.Z + view.Z);
        Vec3d half = NormalizeOrDefault(halfRaw, default);
        if (half.X == 0.0 && half.Y == 0.0 && half.Z == 0.0)
        {
            return 0.0;
        }

        Vec3d n = NormalizeOrDefault(normal, new Vec3d(0.0, 0.0, 1.0));
        double cosGamma = Dot(half, n);
        if (!(cosGamma > 0.0))
        {
            return 0.0;
        }

        double tauSun = ComputeSunTransmittanceCore(band, surfacePosM, sunDir, environment);
        double lobe = Math.Pow(cosGamma, exponent);
        double factor = (exponent + 2.0) / (2.0 * Math.PI);
        return reflectivity * sunIrradiance * tauSun * factor * lobe * daylight;
    }

    private static double WaterGlintExponent(SurfaceMaterialId materialId, OpticalEnvironment environment) => materialId switch
    {
        SurfaceMaterialId.SeawaterCalm => environment.WaterGlintExponentCalm,
        SurfaceMaterialId.SeawaterModerate => environment.WaterGlintExponentModerate,
        SurfaceMaterialId.SeawaterRough => environment.WaterGlintExponentRough,
        _ => environment.WaterGlintExponentModerate,
    };

    private static bool IsWater(SurfaceMaterialId materialId) =>
        materialId is SurfaceMaterialId.SeawaterCalm or SurfaceMaterialId.SeawaterModerate or SurfaceMaterialId.SeawaterRough;

    private static double CloudAlbedo(SpectralBand band) => band switch
    {
        SpectralBand.NearUv => 0.50,
        SpectralBand.Swir => 0.45,
        SpectralBand.MwirCont => 0.12,
        SpectralBand.MwirPlume => 0.03,
        _ => 0.0,
    };

    private static double SurfaceAlbedo(SpectralBand band, SurfaceMaterialId materialId, bool water, bool earthLimb)
    {
        if (earthLimb)
        {
            water = false;
        }

        if (band == SpectralBand.Uvc)
        {
            return water ? 0.02 : 0.0;
        }

        if (band == SpectralBand.NearUv)
        {
            return water ? 0.06 : 0.08;
        }

        if (band is SpectralBand.Swir or SpectralBand.Laser1064 or SpectralBand.Laser1540)
        {
            if (water)
            {
                return 0.04;
            }

            return materialId switch
            {
                SurfaceMaterialId.IceFlat => 0.45,
                SurfaceMaterialId.Forest => 0.12,
                SurfaceMaterialId.Urban => 0.20,
                _ => 0.18,
            };
        }

        if (band is SpectralBand.MwirCont or SpectralBand.MwirPlume)
        {
            return water ? 0.02 : 0.04;
        }

        return 0.0;
    }

    private static double SunIrradiance(SpectralBand band, OpticalEnvironment environment) => band switch
    {
        SpectralBand.Uvc => environment.SunUvcIrradianceWm2,
        SpectralBand.NearUv => environment.SunNearUvIrradianceWm2,
        SpectralBand.Swir => environment.SunSwirIrradianceWm2,
        SpectralBand.MwirCont => environment.SunMwirContIrradianceWm2,
        SpectralBand.MwirPlume => environment.SunMwirPlumeIrradianceWm2,
        SpectralBand.Lwir => environment.SunLwirIrradianceWm2,
        _ => 0.0,
    };

    private static double BlackbodyBandRadianceWm2Sr(SpectralBand band, double temperatureK)
    {
        if (!SpectralBands.IsRadiometric(band))
        {
            return 0.0;
        }

        return ThermalSignatureModel.BlackbodyBandRadianceWm2Sr(band, temperatureK);
    }

    private static bool RayAabbRange2D(
        double originX,
        double originY,
        double directionX,
        double directionY,
        double minX,
        double maxX,
        double minY,
        double maxY,
        out double tEnter,
        out double tExit)
    {
        tEnter = 0.0;
        tExit = double.PositiveInfinity;
        if (!Slab2D(originX, directionX, minX, maxX, ref tEnter, ref tExit) ||
            !Slab2D(originY, directionY, minY, maxY, ref tEnter, ref tExit))
        {
            return false;
        }

        return tExit >= Math.Max(0.0, tEnter);
    }

    private static bool Slab2D(double origin, double direction, double min, double max, ref double tMin, ref double tMax)
    {
        if (Math.Abs(direction) < 1e-15)
        {
            return origin >= min && origin <= max;
        }

        double inverse = 1.0 / direction;
        double t1 = (min - origin) * inverse;
        double t2 = (max - origin) * inverse;
        if (t1 > t2)
        {
            (t1, t2) = (t2, t1);
        }

        if (t1 > tMin)
        {
            tMin = t1;
        }

        if (t2 < tMax)
        {
            tMax = t2;
        }

        return tMin <= tMax;
    }

    private static double SmoothStep(double edge0, double edge1, double x)
    {
        double t = Math.Clamp((x - edge0) / (edge1 - edge0), 0.0, 1.0);
        return t * t * (3.0 - (2.0 * t));
    }

    private static Vec3d NormalizeOrDefault(Vec3d value, Vec3d fallback)
    {
        double lengthSquared = (value.X * value.X) + (value.Y * value.Y) + (value.Z * value.Z);
        if (!(lengthSquared > 0.0) || !double.IsFinite(lengthSquared))
        {
            return fallback;
        }

        double inverse = 1.0 / Math.Sqrt(lengthSquared);
        return new Vec3d(value.X * inverse, value.Y * inverse, value.Z * inverse);
    }

    private static double Dot(Vec3d a, Vec3d b) => (a.X * b.X) + (a.Y * b.Y) + (a.Z * b.Z);

    private static bool IsFinite(Vec3d v) => double.IsFinite(v.X) && double.IsFinite(v.Y) && double.IsFinite(v.Z);
    private static bool Positive(double value) => double.IsFinite(value) && value > 0.0;
    private static bool NonNegative(double value) => double.IsFinite(value) && value >= 0.0;
    private static bool UnitInterval(double value) => double.IsFinite(value) && value >= 0.0 && value <= 1.0;
}
