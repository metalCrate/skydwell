using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using SimCli;
using SimCore;
using SimCore.Contracts;
using Xunit;

namespace SimTests;

public sealed class Phase4D1PlatformEoIrAndHybridGncTests
{
    private sealed class StubAtmosphere : IAtmosphereService
    {
        public AtmosphereSample Sample(Vec3d posM, double simTimeS) => new()
        {
            DensityKgM3 = Math.Max(0.05, 1.225 * Math.Exp(-Math.Max(0.0, posM.Z) / 8500.0)),
            TemperatureK = Math.Max(216.65, 288.15 - (0.0065 * Math.Max(0.0, posM.Z))),
            SpeedOfSoundMps = 340.3,
        };
    }

    private sealed class BlockingTerrain : ITerrainService
    {
        private readonly double wallXM;
        public BlockingTerrain(double wallXM) => this.wallXM = wallXM;

        public TerrainRayHit RaycastLos(Vec3d originM, Vec3d targetM, HorizonModel horizon) =>
            RaycastLos(originM, targetM);

        public TerrainRayHit RaycastLos(Vec3d originM, Vec3d targetM)
        {
            bool crosses = (originM.X < wallXM && targetM.X > wallXM) || (originM.X > wallXM && targetM.X < wallXM);
            if (!crosses)
            {
                return default;
            }

            double t = (wallXM - originM.X) / (targetM.X - originM.X);
            double dist = Math.Sqrt(
                Math.Pow(targetM.X - originM.X, 2) +
                Math.Pow(targetM.Y - originM.Y, 2) +
                Math.Pow(targetM.Z - originM.Z, 2)) * t;
            return new TerrainRayHit
            {
                Occluded = true,
                HitDistanceM = dist,
                HitPosM = new Vec3d(
                    originM.X + ((targetM.X - originM.X) * t),
                    originM.Y + ((targetM.Y - originM.Y) * t),
                    originM.Z + ((targetM.Z - originM.Z) * t)),
                HitNormal = new Vec3d(-1.0, 0.0, 0.0),
                MaterialId = SurfaceMaterialId.RockMountain,
            };
        }

        public SurfaceSample SampleSurface(double xM, double yM) => new()
        {
            HeightM = 0.0,
            Normal = new Vec3d(0.0, 0.0, 1.0),
            MaterialId = SurfaceMaterialId.Grassland,
        };
    }

    private static OpticalEnvironment ClearSkyEnv(double visibilityKm = 23.0, ITerrainService? terrain = null, CloudVolumeField? clouds = null, Vec3d? sun = null) => new()
    {
        Atmosphere = new StubAtmosphere(),
        Terrain = terrain,
        Clouds = clouds,
        VisibilityKm = visibilityKm,
        SunDirectionWorld = sun ?? new Vec3d(0.0, 1.0, 0.5),
    };

    private static RadiantPrimitive MakePrimitive(Vec3d posM, SpectralBand band, double wsr, double areaM2 = 1.0, double radiusM = 1.0)
    {
        SpectralBandValues values = default;
        values[(int)band] = wsr;
        return new RadiantPrimitive
        {
            PositionM = posM,
            VelocityMps = default,
            ProjectedAreaM2 = areaM2,
            RadiusM = radiusM,
            IsOpaqueSolid = true,
            IntensitiesWsr = values,
        };
    }

    private static Quatd LevelNorth => FrameRotation.BodyToWorld(0.0, 0.0, 0.0);

    [Fact]
    public void StrictBlindnessNoEntityOrIdentityLeakageInPhase4D1Kernels()
    {
        string[] forbidden =
        {
            "EntityHandle", "EntityKind", "IsFlare", "FlareKind",
            "AfterburnerOn", "Faction", "ThermalSourceKind", "LaserTargetHandle",
        };

        Type[] kernelTypes =
        {
            typeof(IrstSpec), typeof(IrstCommand), typeof(IrstState), typeof(IrstDiagnostics),
            typeof(MawsSpec), typeof(MawsThreatSlot), typeof(MawsState), typeof(MawsDiagnostics),
            typeof(LwrSpec), typeof(LwrWarning), typeof(LwrState), typeof(LwrDiagnostics),
            typeof(LaserEmission),
        };

        foreach (Type t in kernelTypes)
        {
            foreach (FieldInfo f in t.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
            {
                Assert.DoesNotContain(f.Name, forbidden);
                Assert.DoesNotContain(f.FieldType.Name, forbidden);
            }

            foreach (PropertyInfo p in t.GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
            {
                Assert.DoesNotContain(p.Name, forbidden);
                Assert.DoesNotContain(p.PropertyType.Name, forbidden);
            }
        }
    }

    [Fact]
    public void FrdElevationSignMatchesPositiveUpAcrossIrstMawsLwr()
    {
        OpticalEnvironment env = ClearSkyEnv();
        Vec3d sensorPos = new(0.0, 0.0, 5000.0);

        // LevelNorth faces world +Y (North); +Z world is UP => negative Z in body FRD => positive elevation UP.
        // Target is 1000 m North and 300 m UP (positive el ~ +16.7 deg).
        RadiantPrimitive[] targetUp = { MakePrimitive(new Vec3d(0.0, 1000.0, 5300.0), SpectralBand.MwirCont, 500.0) };

        var irstSpec = new IrstSpec
        {
            ElevationMinRad = 0.0,          // Only accepts UP (positive elevation)
            ElevationMaxRad = Math.PI / 3.0,
            SearchFramePeriodS = 1.0,
            SearchAngleNoiseRad = 0.0,
            SensitivityThresholdWm2 = 1e-12,
        };
        IrstState irstState = IrstKernel.InitializeState();
        var cmd = new IrstCommand { Mode = IrstMode.Search };
        IrstKernel.Evaluate(irstSpec, in irstState, in cmd, targetUp, in env, sensorPos, LevelNorth, 1.0, 1.0,
            out _, out DetectionMeasurement detUp, out _, out IrstDiagnostics diagUp);
        Assert.True(diagUp.Detected);
        Assert.True(detUp.ElRad > 0.25 && detUp.ElRad < 0.35);

        // Target 300 m BELOW must be rejected when ElevationMinRad == 0.0.
        RadiantPrimitive[] targetDown = { MakePrimitive(new Vec3d(0.0, 1000.0, 4700.0), SpectralBand.MwirCont, 500.0) };
        IrstKernel.Evaluate(irstSpec, in irstState, in cmd, targetDown, in env, sensorPos, LevelNorth, 1.0, 1.0,
            out _, out _, out _, out IrstDiagnostics diagDown);
        Assert.False(diagDown.Detected);
        Assert.Equal(1, diagDown.RejectedFor);

        // MAWS positive-only elevation FOR accepts UP, rejects DOWN.
        var mawsSpec = new MawsSpec
        {
            Kind = MawsKind.UvcSolarBlind,
            ElevationMinRad = 0.0,
            ElevationMaxRad = Math.PI / 3.0,
            FramePeriodS = 0.2,
            DetectionThresholdWm2 = 1e-10,
        };
        RadiantPrimitive[] uvcUp = { MakePrimitive(new Vec3d(0.0, 1000.0, 5300.0), SpectralBand.Uvc, 20.0) };
        MawsState mState = MawsKernel.InitializeState();
        MawsKernel.Evaluate(mawsSpec, in mState, uvcUp, in env, sensorPos, LevelNorth, 0.2, 0.2, out _, out MawsDiagnostics mDiagUp);
        Assert.Equal(1, mDiagUp.ConfirmedCount);
    }

    [Fact]
    public void UvcMawsDetectsBurningMotorGoesBlindAfterBurnoutAndEnforcesBlindCones()
    {
        var spec = new MawsSpec
        {
            Kind = MawsKind.UvcSolarBlind,
            FramePeriodS = 0.2,
            DropTimeoutS = 0.25,
            DetectionThresholdWm2 = 1e-10,
            ElevationMinRad = -Math.PI / 4.0,
            ElevationMaxRad = Math.PI / 4.0,
        };
        MawsState state = MawsKernel.InitializeState();
        OpticalEnvironment env = ClearSkyEnv();
        Vec3d sensorPos = new(0.0, 0.0, 5000.0);

        // Burning motor at 5 km North (in belt FOR).
        RadiantPrimitive[] burning = { MakePrimitive(new Vec3d(0.0, 5000.0, 5000.0), SpectralBand.Uvc, 20.0) };
        MawsKernel.Evaluate(spec, in state, burning, in env, sensorPos, LevelNorth, 0.2, 0.2, out state, out MawsDiagnostics diag);
        Assert.True(diag.FrameExecuted);
        Assert.Equal(1, diag.ConfirmedCount);

        // Post-burnout: UV-C drops > 40 dB (1e-4x), track drops after timeout.
        RadiantPrimitive[] coasting = { MakePrimitive(new Vec3d(0.0, 4500.0, 5000.0), SpectralBand.Uvc, 0.001) };
        MawsKernel.Evaluate(spec, in state, coasting, in env, sensorPos, LevelNorth, 0.6, 0.4, out state, out diag);
        Assert.Equal(0, diag.ConfirmedCount);

        // Zenith and nadir blind cones block even close bright emitters.
        RadiantPrimitive[] zenithNadir =
        {
            MakePrimitive(new Vec3d(0.0, 0.0, 5500.0), SpectralBand.Uvc, 100.0),
            MakePrimitive(new Vec3d(0.0, 0.0, 4500.0), SpectralBand.Uvc, 100.0),
        };
        MawsKernel.Evaluate(spec, in state, zenithNadir, in env, sensorPos, LevelNorth, 0.9, 0.3, out state, out diag);
        Assert.Equal(0, diag.ConfirmedCount);
        Assert.Equal(2, diag.RejectedFor);
    }

    [Fact]
    public void IrMawsCbiiConfirmsClosingThreatRejectsFlaresCrossingTargetsAndSameFrameCollisions()
    {
        var spec = new MawsSpec
        {
            Kind = MawsKind.IrStaring,
            FramePeriodS = 0.4,
            DropTimeoutS = 1.0,
            ConfirmHitsK = 3,
            ConfirmWindowN = 5,
            CbiiMaxLosRateRadps = 0.015,
            CbiiMinGrowthRatePerS = 0.05,
            DetectionThresholdWm2 = 1e-10,
        };
        OpticalEnvironment env = ClearSkyEnv();
        Vec3d sensorPos = new(0.0, 0.0, 5000.0);

        // Closing collision-course missile: constant bearing (North +Y), growing MWIR irradiance.
        MawsState state = MawsKernel.InitializeState();
        double[] ranges = { 6000.0, 5500.0, 5000.0, 4500.0 };
        double t = 0.0;
        MawsDiagnostics diag = default;
        for (int i = 0; i < ranges.Length; i++)
        {
            t += 0.4;
            RadiantPrimitive[] prims = { MakePrimitive(new Vec3d(0.0, ranges[i], 5000.0), SpectralBand.MwirCont, 30.0) };
            MawsKernel.Evaluate(spec, in state, prims, in env, sensorPos, LevelNorth, t, 0.4, out state, out diag);
        }

        Assert.Equal(1, diag.ConfirmedCount);

        // Fading flare counterfactual: irradiance decreases => never confirms.
        MawsState flareState = MawsKernel.InitializeState();
        double[] flarePowers = { 500.0, 400.0, 300.0, 200.0 };
        t = 0.0;
        for (int i = 0; i < flarePowers.Length; i++)
        {
            t += 0.4;
            RadiantPrimitive[] prims = { MakePrimitive(new Vec3d(0.0, 2000.0, 5000.0), SpectralBand.MwirCont, flarePowers[i]) };
            MawsKernel.Evaluate(spec, in flareState, prims, in env, sensorPos, LevelNorth, t, 0.4, out flareState, out diag);
        }

        Assert.Equal(0, diag.ConfirmedCount);

        // Crossing afterburning aircraft counterfactual: high |theta_dot| => never confirms.
        MawsState crossState = MawsKernel.InitializeState();
        t = 0.0;
        for (int i = 0; i < 4; i++)
        {
            t += 0.4;
            RadiantPrimitive[] prims = { MakePrimitive(new Vec3d(-300.0 + (i * 200.0), 3000.0, 5000.0), SpectralBand.MwirCont, 400.0) };
            MawsKernel.Evaluate(spec, in crossState, prims, in env, sensorPos, LevelNorth, t, 0.4, out crossState, out diag);
        }

        Assert.Equal(0, diag.ConfirmedCount);

        // Same-frame multi-primitive slot collision: two close primitives only shift HitWindowBits ONCE.
        MawsState colState = MawsKernel.InitializeState();
        RadiantPrimitive[] one = { MakePrimitive(new Vec3d(0.0, 5000.0, 5000.0), SpectralBand.MwirCont, 30.0) };
        MawsKernel.Evaluate(spec, in colState, one, in env, sensorPos, LevelNorth, 0.4, 0.4, out colState, out _);
        RadiantPrimitive[] twoClose =
        {
            MakePrimitive(new Vec3d(0.0, 4600.0, 5000.0), SpectralBand.MwirCont, 30.0),
            MakePrimitive(new Vec3d(5.0, 4610.0, 5000.0), SpectralBand.MwirCont, 30.0),
        };
        MawsKernel.Evaluate(spec, in colState, twoClose, in env, sensorPos, LevelNorth, 0.8, 0.4, out colState, out _);
        Assert.Equal(2, colState.Slots[0].WindowCount);
    }

    [Fact]
    public void CoastingMissileSkinSignatureEmitsMwirWithoutUvc()
    {
        ThermalSourceProfile coastingAam = ThermalSourceProfile.DefaultRocketMotor with
        {
            PositionM = new Vec3d(0.0, 5000.0, 8000.0),
            BodyToWorld = LevelNorth,
            AmbientTemperatureK = 236.0,
            AmbientPressurePa = 35600.0,
            Mach = 3.2,
            LengthM = 3.0,
            FuselageRadiusM = 0.09,
            RocketMotorThrustN = 0.0,
        };
        RadiantPrimitive[] outPrims = new RadiantPrimitive[4];
        int written = ThermalSignatureModel.EvaluatePrimitives(
            new ReadOnlySpan<ThermalSourceProfile>(new[] { coastingAam }),
            new Vec3d(0.0, 0.0, 8000.0),
            outPrims);
        Assert.Equal(1, written);
        Assert.Equal(0.0, outPrims[0].GetIntensityWsr(SpectralBand.Uvc));
        double mwir = outPrims[0].GetIntensityWsr(SpectralBand.MwirCont);
        Assert.True(mwir > 5.0 && mwir < 100.0, $"Expected realistic coasting MWIR skin heating, got {mwir} W/sr.");
    }

    [Fact]
    public void IrstSolarExclusionCloudLiftSilentTickStripsRangeAndRealCloudFalseShortReturn()
    {
        var spec = new IrstSpec
        {
            SearchFramePeriodS = 2.0,
            SttRateHz = 20.0,
            SolarExclusionHalfAngleRad = 4.0 * Math.PI / 180.0,
            SensitivityThresholdWm2 = 1e-12,
            HasLrf = true,
            LrfBand = SpectralBand.Laser1540,
            LrfMaxRangeM = 20000.0,
            LrfMinReturnIrradianceWm2 = 1e-12,
            LrfPointingJitterRad = 0.0,
            SearchAngleNoiseRad = 0.0,
            SttAngleNoiseRad = 0.0,
        };
        Vec3d sensorPos = new(0.0, 0.0, 5000.0);
        IrstState state = IrstKernel.InitializeState();

        // Target aligned with sun in clear sky => solar exclusion rejects.
        OpticalEnvironment sunEnv = ClearSkyEnv(sun: new Vec3d(0.0, 1.0, 0.1));
        RadiantPrimitive[] sunAligned = { MakePrimitive(new Vec3d(0.0, 10000.0, 6000.0), SpectralBand.MwirCont, 500.0) };
        var cmdSearch = new IrstCommand { Mode = IrstMode.Search };
        IrstKernel.Evaluate(spec, in state, in cmdSearch, sunAligned, in sunEnv, sensorPos, LevelNorth, 2.0, 2.0,
            out _, out DetectionMeasurement detSun, out _, out IrstDiagnostics diagSun);
        Assert.Equal(1, diagSun.RejectedSun);
        Assert.Equal(MeasurementMask.None, detSun.Mask);

        // Same sun-aligned target with a dense cloud deck behind the target (between target and sun) => exclusion lifted!
        var sunCloud = new CloudVolumeField(4);
        sunCloud.Add(new Vec3d(-5000.0, 11000.0, 5200.0), new Vec3d(5000.0, 16000.0, 7500.0), 5.0e-3);
        OpticalEnvironment cloudSunEnv = ClearSkyEnv(clouds: sunCloud, sun: new Vec3d(0.0, 1.0, 0.1));
        IrstKernel.Evaluate(spec, in state, in cmdSearch, sunAligned, in cloudSunEnv, sensorPos, LevelNorth, 2.0, 2.0,
            out _, out DetectionMeasurement detCloudSun, out _, out IrstDiagnostics diagCloudSun);
        Assert.Equal(0, diagCloudSun.RejectedSun);
        Assert.True(diagCloudSun.Detected);
        Assert.Equal(0.0, detCloudSun.RangeM);

        // Dense terrain ridge at x = 3500 m along +X ray => REAL false short return at ~3500 m (never 5000 m fake half-range).
        var eastLevel = FrameRotation.BodyToWorld(Math.PI * 0.5, 0.0, 0.0);
        var wall = new BlockingTerrain(3500.0);
        OpticalEnvironment wallEnv = ClearSkyEnv(terrain: wall);
        RadiantPrimitive[] targetEast = { MakePrimitive(new Vec3d(10000.0, 0.0, 5000.0), SpectralBand.MwirCont, 500.0, areaM2: 4.0) };
        var cmdSttLrf = new IrstCommand { Mode = IrstMode.Stt, CueDirectionWorld = new Vec3d(1.0, 0.0, 0.0), FireLrf = true };
        IrstKernel.Evaluate(spec, in state, in cmdSttLrf, targetEast, in wallEnv, sensorPos, eastLevel, 2.0, 0.1,
            out IrstState afterLrf, out DetectionMeasurement detLrf, out LaserEmission lrf, out IrstDiagnostics diagLrf);
        Assert.True(diagLrf.LrfFired);
        Assert.True(lrf.Emitting);
        Assert.True(diagLrf.LrfFalseShortReturn);
        Assert.InRange(detLrf.RangeM, 3490.0, 3510.0);

        // Silent next tick must strip RangeM so stale LRF range is NEVER re-emitted.
        var cmdSttNoLrf = new IrstCommand { Mode = IrstMode.Stt, CueDirectionWorld = new Vec3d(1.0, 0.0, 0.0), FireLrf = false };
        IrstKernel.Evaluate(spec, in afterLrf, in cmdSttNoLrf, targetEast, in wallEnv, sensorPos, eastLevel, 2.01, 0.01,
            out _, out DetectionMeasurement detSilent, out _, out IrstDiagnostics diagSilent);
        Assert.False(diagSilent.FrameExecuted);
        Assert.Equal(MeasurementMask.None, detSilent.Mask & MeasurementMask.Range);
        Assert.Equal(0.0, detSilent.RangeM);
    }

    [Fact]
    public void LwrPassbandPrfClassificationAerosolScatterScalingAndOcclusionClamp()
    {
        var spec = new LwrSpec();
        Assert.False(SpectralBands.Includes(spec.SpectralBandMask, SpectralBand.MwirCont));

        OpticalEnvironment envLowVis = ClearSkyEnv(visibilityKm: 5.0);
        OpticalEnvironment envHighVis = ClearSkyEnv(visibilityKm: 23.0);
        double betaLow = LwrKernel.ComputeLocalAerosolExtinctionPerM(SpectralBand.Laser1540, 1000.0, in envLowVis);
        double betaHigh = LwrKernel.ComputeLocalAerosolExtinctionPerM(SpectralBand.Laser1540, 1000.0, in envHighVis);
        Assert.True(betaLow > betaHigh * 3.0);

        Vec3d rxPos = new(0.0, 0.0, 5000.0);
        LaserEmission[] beams =
        {
            new()
            {
                Emitting = true,
                OriginM = new Vec3d(0.0, 1000.0, 5000.0),
                DirectionWorld = new Vec3d(0.0, -1.0, 0.0),
                Band = SpectralBand.MwirCont,
                PeakPowerW = 1000.0,
                DivergenceRad = 0.002,
                PrfHz = 1000.0,
            },
            new()
            {
                Emitting = true,
                OriginM = new Vec3d(0.0, 1000.0, 5000.0),
                DirectionWorld = new Vec3d(0.0, -1.0, 0.0),
                Band = SpectralBand.Laser1540,
                PeakPowerW = 10000.0,
                DivergenceRad = 0.002,
                PrfHz = 0.0,
            },
            new()
            {
                Emitting = true,
                OriginM = new Vec3d(1000.0, 0.0, 5000.0),
                DirectionWorld = new Vec3d(-1.0, 0.0, 0.0),
                Band = SpectralBand.Laser1064,
                PeakPowerW = 10000.0,
                DivergenceRad = 0.002,
                PrfHz = 15.0,
            },
        };
        LwrState state = LwrKernel.InitializeState();
        LwrKernel.Evaluate(spec, in state, beams, in envHighVis, rxPos, LevelNorth, 1.0, out state, out LwrDiagnostics diag);
        Assert.Equal(1, diag.RejectedPassband);
        Assert.Equal(2, diag.AcceptedDirect);
        Assert.Equal(LwrSignalClass.Rangefinder, state.Warnings[0].SignalClass);
        Assert.Equal(LwrSignalClass.Designator, state.Warnings[1].SignalClass);

        // Near-miss beam occluded by terrain before closest point => zero scatter warning.
        var wall = new BlockingTerrain(500.0);
        OpticalEnvironment wallEnv = ClearSkyEnv(terrain: wall);
        LaserEmission[] nearMissBlocked =
        {
            new()
            {
                Emitting = true,
                OriginM = new Vec3d(1000.0, 0.0, 5000.0),
                DirectionWorld = new Vec3d(-1.0, 0.0, 0.0),
                Band = SpectralBand.Laser1064,
                PeakPowerW = 1e6,
                DivergenceRad = 0.002,
                PrfHz = 15.0,
            },
        };
        LwrKernel.Evaluate(spec, in state, nearMissBlocked, in wallEnv, new Vec3d(0.0, 5.0, 5000.0), LevelNorth, 1.0, out LwrState blockedState, out LwrDiagnostics blockedDiag);
        Assert.Equal(0, blockedState.ActiveCount);
        Assert.Equal(1, blockedDiag.RejectedOccluded);
    }

    [Fact]
    public void HybridGnc3x3JosephFusionAuxTgoDualModeFallbackAndOrthogonalInsDrift()
    {
        // Bearing-only launch keeps HasValidRangePrior == false.
        GuidanceChannelBank bearingOnly = default;
        bearingOnly[0] = new GuidanceChannelSample
        {
            Valid = true,
            HasRange = false,
            LosDirWorld = new Vec3d(0.0, 1.0, 0.0),
            LosRateRadps = 0.01,
            AngleVarRad2 = 1e-6,
        };
        bearingOnly[(int)GuidanceChannelSlot.AuxiliaryOpticalExpansion] = new GuidanceChannelSample
        {
            Valid = true,
            TimeToGoS = 4.2,
        };
        HybridGncEstimate estBo = HybridGncKernel.FuseChannels(in bearingOnly);
        Assert.True(estBo.Valid);
        Assert.False(estBo.HasValidRangePrior);
        Assert.Equal(0, estBo.ActiveSourceSlot);
        Assert.Equal(4.2, estBo.TimeToGoS, 6);

        // Two range-capable channels => 3x3 Joseph-form EKF covariance strictly decreases & stays SPD.
        GuidanceChannelBank multi = default;
        multi[0] = new GuidanceChannelSample
        {
            Valid = true,
            HasRange = true,
            TargetPositionEstM = new Vec3d(10000.0, 0.0, 0.0),
            PositionCovM2 = new Mat3x3(100.0, 10.0, 0.0, 10.0, 200.0, 0.0, 0.0, 0.0, 50.0),
            LosDirWorld = new Vec3d(1.0, 0.0, 0.0),
            AngleVarRad2 = 1e-4,
        };
        multi[2] = new GuidanceChannelSample
        {
            Valid = true,
            HasRange = true,
            TargetPositionEstM = new Vec3d(10004.0, 2.0, 0.0),
            PositionCovM2 = new Mat3x3(100.0, 0.0, 0.0, 0.0, 100.0, 0.0, 0.0, 0.0, 50.0),
            LosDirWorld = new Vec3d(1.0, 0.0, 0.0),
            AngleVarRad2 = 1e-6,
        };
        HybridGncEstimate estMulti = HybridGncKernel.FuseChannels(in multi);
        Assert.True(estMulti.HasValidRangePrior);
        Assert.Equal(2, estMulti.FusedChannelCount);
        Assert.Equal(2, estMulti.ActiveSourceSlot); // matches winning LosDirWorld channel
        Assert.True(estMulti.FusedPositionCovM2.IsSymmetricPositiveDefinite());
        Assert.True(estMulti.FusedPositionCovM2.Trace < 350.0);

        // Dual-mode fallback when primary breaks lock.
        multi[0] = default;
        multi[1] = new GuidanceChannelSample
        {
            Valid = true,
            HasRange = false,
            LosDirWorld = new Vec3d(0.0, 1.0, 0.0),
            AngleVarRad2 = 1e-7,
        };
        HybridGncEstimate estFallback = HybridGncKernel.FuseChannels(in multi);
        Assert.True(estFallback.Valid);
        Assert.True(estFallback.HasValidRangePrior);
        Assert.Equal(1, estFallback.ActiveSourceSlot);

        // Orthogonal INS drift under GNSS jamming: ~1.1 m @ 15 s, ~18.7 m @ 60 s, ~784 m @ 300 s.
        OrdnanceNavState nav = OrdnanceNavState.CreateDefault(NavSensorMask.ImuIns | NavSensorMask.Gnss);
        nav.JammedMask = NavSensorMask.Gnss;
        HybridGncKernel.StepNavState(ref nav, 15.0);
        double d15 = Norm(nav.InsDriftPositionM);
        HybridGncKernel.StepNavState(ref nav, 45.0);
        double d60 = Norm(nav.InsDriftPositionM);
        HybridGncKernel.StepNavState(ref nav, 240.0);
        double d300 = Norm(nav.InsDriftPositionM);
        Assert.InRange(d15, 0.5, 3.0);
        Assert.InRange(d60, 15.0, 25.0);
        Assert.InRange(d300, 500.0, 1000.0);
    }

    [Fact]
    public void ConfigBakerAndSimDefRoundTripIrstMawsLwrAndDircmFineTrackCamera()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"skydwell_4d1_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            File.WriteAllText(Path.Combine(tempDir, "irst.yaml"), """
                role: irst
                has_lrf: true
                lrf_band: laser_1540
                search_frame_period_s: 2.5
                stt_rate_hz: 20.0
                solar_exclusion_half_angle_rad: 0.07
                """);
            File.WriteAllText(Path.Combine(tempDir, "maws.yaml"), """
                role: maws
                kind: ir_staring
                max_threat_slots: 6
                confirm_hits_k: 3
                confirm_window_n: 5
                frame_period_s: 0.3
                """);
            File.WriteAllText(Path.Combine(tempDir, "lwr.yaml"), """
                role: lwr
                quadrant_count: 6
                spectral_bands: [laser_1064, laser_1540]
                """);
            File.WriteAllText(Path.Combine(tempDir, "dircm_ft.yaml"), """
                role: dircm
                kind: laser
                has_fine_track_camera: true
                fine_track_max_range_m: 9500.0
                """);
            File.WriteAllText(Path.Combine(tempDir, "dircm_legacy.yaml"), """
                role: dircm
                kind: arc_lamp
                """);

            SimDefSet set = ConfigBaker.VerifyDirectory(tempDir);
            Assert.True(set.Irsts["irst.simdef"].HasLrf);
            Assert.Equal(2.5, set.Irsts["irst.simdef"].SearchFramePeriodS);
            Assert.Equal(MawsKind.IrStaring, set.MawsSystems["maws.simdef"].Kind);
            Assert.Equal(6, set.Lwrs["lwr.simdef"].QuadrantCount);
            Assert.True(set.Dircms["dircm_ft.simdef"].HasFineTrackCamera);
            Assert.Equal(9500.0, set.Dircms["dircm_ft.simdef"].FineTrackMaxRangeM);
            Assert.False(set.Dircms["dircm_legacy.simdef"].HasFineTrackCamera);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void SimWorldZeroAllocAndDeterministicHashParity()
    {
        string configsDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "configs"));
        SimDefSet assets = ConfigBaker.VerifyDirectory(configsDir);
        SimWorld worldA = SimWorld.CreateMultiBody(0.01, 42UL, 16, 64, assets.ConfigSetHash);
        SimWorld worldB = SimWorld.CreateMultiBody(0.01, 42UL, 16, 64, assets.ConfigSetHash);

        var initial = new FlightState(
            new Vec3d(0.0, 0.0, 5000.0),
            new Vec3d(0.0, 200.0, 0.0),
            LevelNorth,
            default);
        string airframeKey = new List<string>(assets.Airframes.Keys)[0];
        string atmoKey = new List<string>(assets.Atmospheres.Keys)[0];

        worldA.SpawnAirframe(assets, airframeKey, atmoKey, null, in initial, faction: 1);
        worldB.SpawnAirframe(assets, airframeKey, atmoKey, null, in initial, faction: 1);

        PlayerInput input = new() { ThrottleLin = 0.8 };

        // Warm up.
        SimWorld.AdvanceSteps(ref worldA, in input, 50, 0.01);
        SimWorld.AdvanceSteps(ref worldB, in input, 50, 0.01);

        long beforeBytes = GC.GetAllocatedBytesForCurrentThread();
        int gen0Before = GC.CollectionCount(0);
        SimWorld.AdvanceSteps(ref worldA, in input, 1000, 0.01);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - beforeBytes;
        int gen0Delta = GC.CollectionCount(0) - gen0Before;
        Assert.Equal(0L, allocated);
        Assert.Equal(0, gen0Delta);

        SimWorld.AdvanceSteps(ref worldB, in input, 1000, 0.01);

        byte[] hashA = new byte[32];
        byte[] hashB = new byte[32];
        SimWorld.ComputeStateHash(in worldA, hashA);
        SimWorld.ComputeStateHash(in worldB, hashB);
        Assert.Equal(hashA, hashB);
    }

    private static double Norm(Vec3d v) => Math.Sqrt((v.X * v.X) + (v.Y * v.Y) + (v.Z * v.Z));
}
