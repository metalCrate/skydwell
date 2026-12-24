using System;
using System.Buffers.Binary;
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

    private static double DotProduct(Vec3d a, Vec3d b) => (a.X * b.X) + (a.Y * b.Y) + (a.Z * b.Z);

    private static double AngleBetween(Vec3d a, Vec3d b)
    {
        double denom = Norm(a) * Norm(b);
        return denom > 0.0 ? Math.Acos(Math.Clamp(DotProduct(a, b) / denom, -1.0, 1.0)) : 0.0;
    }

    private static void AssertVecNear(Vec3d expected, Vec3d actual, double tolerance = 1e-9)
    {
        Assert.InRange(Math.Abs(expected.X - actual.X), 0.0, tolerance);
        Assert.InRange(Math.Abs(expected.Y - actual.Y), 0.0, tolerance);
        Assert.InRange(Math.Abs(expected.Z - actual.Z), 0.0, tolerance);
    }

    private static Vec3d AddVec(Vec3d a, Vec3d b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);

    private static Vec3d SubVec(Vec3d a, Vec3d b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);

    private static Vec3d ScaleVec(Vec3d v, double s) => new(v.X * s, v.Y * s, v.Z * s);

    private static Vec3d UnitVec(Vec3d v)
    {
        double n = Norm(v);
        return n > 0.0 ? new Vec3d(v.X / n, v.Y / n, v.Z / n) : default;
    }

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

        // Kernel method signatures (parameters and return types) must also stay blind.
        Type[] kernelClasses = { typeof(IrstKernel), typeof(MawsKernel), typeof(LwrKernel) };
        foreach (Type kc in kernelClasses)
        {
            foreach (MethodInfo m in kc.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            {
                Assert.DoesNotContain(m.Name, forbidden);
                AssertTypeBlind(m.ReturnType, forbidden);
                foreach (ParameterInfo p in m.GetParameters())
                {
                    Assert.DoesNotContain(p.Name ?? string.Empty, forbidden);
                    AssertTypeBlind(p.ParameterType, forbidden);
                }
            }
        }

        // Behavioral parity: identical physical blind inputs give identical outputs regardless
        // of twin state instances (deterministic, identity-free evaluation).
        OpticalEnvironment env = ClearSkyEnv();
        Vec3d sensorPos = new(0.0, 0.0, 5000.0);
        RadiantPrimitive[] primsA = { MakePrimitive(new Vec3d(0.0, 3000.0, 5000.0), SpectralBand.Uvc, 20.0) };
        var mawsSpec = new MawsSpec { Kind = MawsKind.UvcSolarBlind, FramePeriodS = 0.2 };
        MawsState sA = MawsKernel.InitializeState();
        MawsState sB = MawsKernel.InitializeState();
        MawsKernel.Evaluate(mawsSpec, in sA, primsA, in env, sensorPos, LevelNorth, 0.2, 0.2, out sA, out MawsDiagnostics mA);
        MawsKernel.Evaluate(mawsSpec, in sB, primsA, in env, sensorPos, LevelNorth, 0.2, 0.2, out sB, out MawsDiagnostics mB);
        Assert.Equal(mA, mB);
        Assert.Equal(sA.Slots[0].LosDirWorld, sB.Slots[0].LosDirWorld);
        Assert.Equal(sA.Slots[0].CueToken, sB.Slots[0].CueToken);
    }

    private static void AssertTypeBlind(Type? type, string[] forbidden)
    {
        if (type is null)
        {
            return;
        }

        Assert.DoesNotContain(type.Name, forbidden);
        if (type.HasElementType)
        {
            AssertTypeBlind(type.GetElementType(), forbidden);
        }

        if (type.IsGenericType)
        {
            foreach (Type arg in type.GetGenericArguments())
            {
                AssertTypeBlind(arg, forbidden);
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
            SearchFramePeriodS = 1.5,
            SearchAngleNoiseRad = 0.0,
            SensitivityThresholdWm2 = 1e-12,
        };
        IrstState irstState = IrstKernel.InitializeState();
        var cmd = new IrstCommand { Mode = IrstMode.Search };
        IrstKernel.Evaluate(irstSpec, in irstState, in cmd, targetUp, in env, sensorPos, LevelNorth, 1.5, 1.5,
            out _, out DetectionMeasurement detUp, out _, out IrstDiagnostics diagUp);
        Assert.True(diagUp.Detected);
        Assert.True(detUp.ElRad > 0.25 && detUp.ElRad < 0.35);

        // Target 300 m BELOW must be rejected when ElevationMinRad == 0.0.
        RadiantPrimitive[] targetDown = { MakePrimitive(new Vec3d(0.0, 1000.0, 4700.0), SpectralBand.MwirCont, 500.0) };
        IrstKernel.Evaluate(irstSpec, in irstState, in cmd, targetDown, in env, sensorPos, LevelNorth, 1.5, 1.5,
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

        // LWR consumes the same sensor FRD attitude. Its elevation FOR is symmetric
        // (|el| <= ElevationHalfAngleRad), so the sign convention is exercised through the
        // azimuth quadrant (positive az = right = body +Y), the AoAWorld quadrant centre and
        // the elevation magnitude gate: a source 20 deg above the sensor horizon is accepted
        // in quadrant 1 (right, AoAWorld = world East), and a source 35 deg above the horizon
        // is rejected by the 30 deg elevation limit even though it is due right.
        var lwrSpec = new LwrSpec { QuadrantCount = 4, ElevationHalfAngleRad = Math.PI / 6.0, SensitivityThresholdWm2 = 1e-9 };
        const double beaconRangeM = 1000.0;
        Vec3d rightUpWorld = AddVec(sensorPos, RotateSensorDir(LevelNorth, Math.PI * 0.5, 20.0 * Math.PI / 180.0, beaconRangeM));
        Vec3d farUpRightWorld = AddVec(sensorPos, RotateSensorDir(LevelNorth, Math.PI * 0.5, 35.0 * Math.PI / 180.0, beaconRangeM));
        LwrState lwrState = LwrKernel.InitializeState();
        LaserEmission rightUpBeam = MakeLaserToward(sensorPos, rightUpWorld, SpectralBand.Laser1064, 1000.0, 0.002, 15.0);
        LwrKernel.Evaluate(lwrSpec, in lwrState, new[] { rightUpBeam }, in env, sensorPos, LevelNorth, 1.0, out LwrState lwrNext, out LwrDiagnostics lwrDiag);
        Assert.Equal(1, lwrDiag.EvaluatedBeams);
        Assert.Equal(0, lwrDiag.RejectedFor);
        Assert.Equal(1, lwrDiag.AcceptedDirect);
        Assert.Equal(1, lwrNext.ActiveCount);
        LwrWarning rightUpWarning = lwrNext.Warnings[0];
        Assert.True(rightUpWarning.Valid);
        Assert.Equal(SpectralBand.Laser1064, rightUpWarning.Band);
        Assert.Equal(LwrSignalClass.Designator, rightUpWarning.SignalClass);
        Assert.Equal(1, rightUpWarning.QuadrantIndex); // quadrant centre az = +pi/2 => right = world +X (East) at LevelNorth
        AssertVecNear(new Vec3d(1.0, 0.0, 0.0), rightUpWarning.AoAWorld);
        Assert.True(rightUpWarning.IrradianceWm2 > 0.0);

        // Positive-up sign: right and 35 deg above the horizon exceeds the +30 deg upper
        // bound; the mirrored source 35 deg BELOW the horizon would equally exceed the -30 deg
        // lower bound, and a source at exactly the sensor horizontal plane is accepted.
        LaserEmission farUpBeam = MakeLaserToward(sensorPos, farUpRightWorld, SpectralBand.Laser1064, 1000.0, 0.002, 15.0);
        LwrKernel.Evaluate(lwrSpec, in lwrState, new[] { farUpBeam }, in env, sensorPos, LevelNorth, 1.0, out LwrState lwrRejected, out LwrDiagnostics lwrRejectDiag);
        Assert.Equal(1, lwrRejectDiag.RejectedFor);
        Assert.Equal(0, lwrRejected.ActiveCount);
        Vec3d rightLevelWorld = AddVec(sensorPos, RotateSensorDir(LevelNorth, Math.PI * 0.5, 0.0, beaconRangeM));
        LaserEmission rightLevelBeam = MakeLaserToward(sensorPos, rightLevelWorld, SpectralBand.Laser1064, 1000.0, 0.002, 15.0);
        LwrKernel.Evaluate(lwrSpec, in lwrState, new[] { rightLevelBeam }, in env, sensorPos, LevelNorth, 1.0, out LwrState lwrLevel, out LwrDiagnostics lwrLevelDiag);
        Assert.Equal(0, lwrLevelDiag.RejectedFor);
        Assert.Equal(1, lwrLevel.ActiveCount);
        Assert.Equal(1, lwrLevel.Warnings[0].QuadrantIndex);
        AssertVecNear(new Vec3d(1.0, 0.0, 0.0), lwrLevel.Warnings[0].AoAWorld);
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
        Assert.Equal(2u, colState.NextCueToken); // only one threat slot allocated; no duplicate for second primitive
        int activeSlots = 0;
        for (int s = 0; s < spec.MaxThreatSlots; s++)
        {
            if (colState.Slots[s].Active)
            {
                activeSlots++;
            }
        }

        Assert.Equal(1, activeSlots);

        // First-frame multi-primitive target: a fresh state seeing two close primitives in the
        // SAME frame must cluster them into one pending detection/slot (previous fix only
        // covered primitives matching an already-seeded slot).
        MawsState freshState = MawsKernel.InitializeState();
        RadiantPrimitive[] firstFrameClose =
        {
            MakePrimitive(new Vec3d(0.0, 5000.0, 5000.0), SpectralBand.MwirCont, 30.0),
            MakePrimitive(new Vec3d(5.0, 5010.0, 5000.0), SpectralBand.MwirCont, 48.0),
        };
        MawsKernel.Evaluate(spec, in freshState, firstFrameClose, in env, sensorPos, LevelNorth, 0.4, 0.4, out freshState, out _);
        int freshActiveSlots = 0;
        for (int s = 0; s < spec.MaxThreatSlots; s++)
        {
            if (freshState.Slots[s].Active)
            {
                freshActiveSlots++;
            }
        }

        Assert.Equal(1, freshActiveSlots);
        Assert.Equal(2u, freshState.NextCueToken); // one threat = one slot/CueToken on first frame too
        Assert.Equal(1, freshState.Slots[0].WindowCount);
        Assert.True(freshState.Slots[0].LastIrradianceWm2 > 30.0 / (5000.0 * 5000.0), "Clustered first-frame pending slot should keep the stronger primitive return.");
    }

    [Fact]
    public void HybridGncConsumesFusedAuxiliaryTimeToGoAndIgnoresTgoOnlyLos()
    {
        SimDefSet assets = BuildAssets(("aam.simdef", DigitalHybridMissileYaml()));
        OrdnanceDefinition def = assets.Ordnances["aam.simdef"];
        IAtmosphereService atmo = assets.Atmospheres["air.simdef"];
        var setup = new OrdnanceSetup(def, atmo, "aam.simdef", "air.simdef");
        NavSensorMask installed = def.Guidance!.InstalledNavSensors;
        var st = new OrdnanceState(new Vec3d(0.0, 0.0, 5000.0), new Vec3d(0.0, 250.0, 0.0), LevelNorth, default, 0.0);
        var target = new Vec3d(0.0, 3000.0, 5000.0);
        var baseGuidance = new OrdnanceGuidanceState(
            FinPitchRad: 0.0, FinYawRad: 0.0, TvcPitchRad: 0.0, TvcYawRad: 0.0,
            GuidanceElapsedS: 0.015, CmdRatePitchRadps: 0.0, CmdRateYawRadps: 0.0,
            GuidanceInitialized: true, HobsLatched: true, ActiveNavSensors: installed);

        // 1) t_go-only auxiliary slot must never win ActiveSourceSlot or zero the LOS.
        GuidanceChannelBank tgoOnlyBank = default;
        tgoOnlyBank[(int)GuidanceChannelSlot.AuxiliaryOpticalExpansion] = new GuidanceChannelSample
        {
            Valid = true,
            TimeToGoS = 1.0,
        };
        HybridGncEstimate tgoOnlyEst = HybridGncKernel.FuseChannels(in tgoOnlyBank);
        Assert.False(tgoOnlyEst.Valid);
        Assert.NotEqual((int)GuidanceChannelSlot.AuxiliaryOpticalExpansion, tgoOnlyEst.ActiveSourceSlot);

        GuidanceChannelBank withLosBank = default;
        withLosBank[(int)GuidanceChannelSlot.SecondarySeeker] = new GuidanceChannelSample
        {
            Valid = true,
            HasRange = false,
            LosDirWorld = new Vec3d(0.15, 0.988686, 0.0),
            LosRateRadps = 0.01,
            AngleVarRad2 = 2e-4,
        };
        withLosBank[(int)GuidanceChannelSlot.AuxiliaryOpticalExpansion] = new GuidanceChannelSample
        {
            Valid = true,
            TimeToGoS = 1.0,
        };
        HybridGncEstimate withLosEst = HybridGncKernel.FuseChannels(in withLosBank);
        Assert.True(withLosEst.Valid);
        Assert.Equal((int)GuidanceChannelSlot.SecondarySeeker, withLosEst.ActiveSourceSlot);
        Assert.True(Norm(withLosEst.LosDirWorld) > 0.99);
        Assert.Equal(1.0, withLosEst.TimeToGoS);

        // 2) Primary invalid + secondary/datalink fallback + caller-owned auxiliary t_go:
        //    StepGuided must preserve slot [3], consume fused t_go, and update on TerminalHz
        //    cadence (t_go = 1.0 s < 2 s => 80 Hz) at elapsed 0.025 s instead of skipping as 25 Hz.
        GuidanceChannelBank fallbackBank = default;
        fallbackBank[(int)GuidanceChannelSlot.SecondarySeeker] = new GuidanceChannelSample
        {
            Valid = true,
            HasRange = true,
            TargetPositionEstM = new Vec3d(400.0, 2600.0, 5000.0),
            PositionVarM2 = 900.0,
            PositionCovM2 = Mat3x3.Diagonal(900.0),
            LosDirWorld = new Vec3d(0.15, 0.988686, 0.0),
            AngleVarRad2 = 1e-4,
        };
        fallbackBank[(int)GuidanceChannelSlot.MidcourseDatalink] = new GuidanceChannelSample
        {
            Valid = true,
            HasRange = true,
            TargetPositionEstM = new Vec3d(500.0, 2400.0, 5000.0),
            PositionVarM2 = 1600.0,
            PositionCovM2 = Mat3x3.Diagonal(1600.0),
            LosDirWorld = new Vec3d(0.18, 0.98, 0.0),
            AngleVarRad2 = 1e-5,
            TimeToGoS = 1.0,
        };
        fallbackBank[(int)GuidanceChannelSlot.AuxiliaryOpticalExpansion] = new GuidanceChannelSample
        {
            Valid = true,
            TimeToGoS = 1.0,
        };
        OrdnanceNavState nav = OrdnanceNavState.CreateDefault(installed);
        nav.JammedMask = NavSensorMask.None;
        var invalidTrack = default(OrdnanceTrackEstimate);
        OrdnanceGuidanceState gsTerminal = baseGuidance;
        OrdnanceDynamics.StepGuided(setup, in st, in gsTerminal, in invalidTrack, 0.01, 0.01, ref nav, ref fallbackBank, out gsTerminal);
        Assert.True(fallbackBank[(int)GuidanceChannelSlot.AuxiliaryOpticalExpansion].Valid, "Caller-owned auxiliary t_go must survive primary lock loss.");
        HybridGncEstimate lateEst = HybridGncKernel.FuseChannels(in fallbackBank);
        Assert.Equal(1.0, lateEst.TimeToGoS);
        Assert.Equal(2, lateEst.ActiveSourceSlot);
        Assert.True(Math.Abs(gsTerminal.CmdRateYawRadps) + Math.Abs(gsTerminal.CmdRatePitchRadps) > 1e-4, "TerminalHz cadence should have updated commands from fused t_go=1.0 s.");

        // Same bank but auxiliary t_go = 10 s (> 2 s => MidcourseHz 25 Hz): elapsed 0.025 s
        // must skip the update, leaving the prior commands untouched.
        GuidanceChannelBank slowBank = fallbackBank;
        slowBank[(int)GuidanceChannelSlot.AuxiliaryOpticalExpansion] = new GuidanceChannelSample
        {
            Valid = true,
            TimeToGoS = 10.0,
        };
        OrdnanceNavState navSlow = OrdnanceNavState.CreateDefault(installed);
        navSlow.JammedMask = NavSensorMask.None;
        OrdnanceGuidanceState gsMidcourse = baseGuidance;
        OrdnanceDynamics.StepGuided(setup, in st, in gsMidcourse, in invalidTrack, 0.01, 0.01, ref navSlow, ref slowBank, out gsMidcourse);
        Assert.Equal(0.0, gsMidcourse.CmdRateYawRadps);
        Assert.Equal(0.0, gsMidcourse.CmdRatePitchRadps);
        Assert.True(gsMidcourse.GuidanceElapsedS > 0.02, "MidcourseHz 25 Hz should not update at 0.025 s elapsed.");
        Console.WriteLine($"PHASE4D1_GATES HYBRID_TGO tgo1.0Yaw={gsTerminal.CmdRateYawRadps:F5} elapsed={gsTerminal.GuidanceElapsedS:F5}; tgo10Yaw={gsMidcourse.CmdRateYawRadps:F5} elapsed={gsMidcourse.GuidanceElapsedS:F5}");

        // 3) Closing-speed fallback recomputes tGo: geometric closure from track velocity is
        //    zero, so track.ClosingSpeedMps=500 at range ~500 m yields tGo~1 s (<2 s => TerminalHz)
        //    and an update at elapsed 0.025 s. Before the fix tGo stayed +infinity (MidcourseHz).
        var shortState = new OrdnanceState(new Vec3d(0.0, 0.0, 5000.0), new Vec3d(0.0, 250.0, 0.0), LevelNorth, default, 0.0);
        var shortTrack = new OrdnanceTrackEstimate(
            true,
            new Vec3d(150.0, 480.0, 5000.0),
            new Vec3d(50.0, 250.0, 0.0), // lateral relative velocity => geometric closing speed <= 0
            default,
            OrdnanceTrackKind.Cartesian3D,
            default,
            default,
            500.0);
        GuidanceChannelBank shortBank = default;
        OrdnanceNavState navShort = OrdnanceNavState.CreateDefault(installed);
        navShort.JammedMask = NavSensorMask.None;
        OrdnanceGuidanceState gsShort = baseGuidance;
        OrdnanceDynamics.StepGuided(setup, in shortState, in gsShort, in shortTrack, 0.01, 0.01, ref navShort, ref shortBank, out gsShort);
        Assert.True(Math.Abs(gsShort.CmdRateYawRadps) + Math.Abs(gsShort.CmdRatePitchRadps) > 1e-4, "Recomputed tGo from track.ClosingSpeedMps should select TerminalHz and update at 0.025 s.");
        Assert.True(gsShort.GuidanceElapsedS < 0.02, "TerminalHz update should consume elapsed time.");
        Console.WriteLine($"PHASE4D1_GATES HYBRID_TGO_FALLBACK yaw={gsShort.CmdRateYawRadps:F5} elapsed={gsShort.GuidanceElapsedS:F5}");

        // 4) Track-derived auxiliary t_go is marked PrimaryDerived and cleared when the primary
        //    track stops supplying t_go or loses lock; caller-owned auxiliary t_go is preserved.
        var primTrack = new OrdnanceTrackEstimate(
            true,
            new Vec3d(150.0, 2900.0, 5000.0),
            new Vec3d(50.0, 250.0, 0.0),
            default,
            OrdnanceTrackKind.Cartesian3D,
            default,
            default,
            500.0,
            ClosingSpeedSource.None,
            1.5);
        GuidanceChannelBank primaryBank = default;
        OrdnanceNavState navPrim = OrdnanceNavState.CreateDefault(installed);
        navPrim.JammedMask = NavSensorMask.None;
        OrdnanceGuidanceState gsPrim = baseGuidance with { CmdRatePitchRadps = 0.0, CmdRateYawRadps = 0.0, GuidanceElapsedS = 0.0 };
        OrdnanceDynamics.StepGuided(setup, in st, in gsPrim, in primTrack, 0.01, 0.01, ref navPrim, ref primaryBank, out gsPrim);
        Assert.True(primaryBank[(int)GuidanceChannelSlot.AuxiliaryOpticalExpansion].Valid);
        Assert.True(primaryBank[(int)GuidanceChannelSlot.AuxiliaryOpticalExpansion].PrimaryDerived);
        Assert.Equal(1.5, primaryBank[(int)GuidanceChannelSlot.AuxiliaryOpticalExpansion].TimeToGoS);
        Assert.Equal(1.5, HybridGncKernel.FuseChannels(in primaryBank).TimeToGoS);

        // Break primary lock: primary-derived slot [3] must be cleared (no stale t_go override).
        OrdnanceDynamics.StepGuided(setup, in st, in gsPrim, in invalidTrack, 0.01, 0.01, ref navPrim, ref primaryBank, out gsPrim);
        Assert.False(primaryBank[(int)GuidanceChannelSlot.AuxiliaryOpticalExpansion].Valid);
        Assert.Equal(0.0, HybridGncKernel.FuseChannels(in primaryBank).TimeToGoS);

        // Valid track with no t_go must not erase a caller-owned auxiliary sample.
        GuidanceChannelBank callerBank = default;
        callerBank[(int)GuidanceChannelSlot.AuxiliaryOpticalExpansion] = new GuidanceChannelSample
        {
            Valid = true,
            TimeToGoS = 2.5,
            TimestampS = 0.0,
        };
        var noTgoTrack = primTrack with { EstimatedTimeToGoS = 0.0 };
        OrdnanceNavState navCaller = OrdnanceNavState.CreateDefault(installed);
        navCaller.JammedMask = NavSensorMask.None;
        OrdnanceGuidanceState gsCaller = baseGuidance;
        OrdnanceDynamics.StepGuided(setup, in st, in gsCaller, in noTgoTrack, 0.01, 0.01, ref navCaller, ref callerBank, out gsCaller);
        Assert.True(callerBank[(int)GuidanceChannelSlot.AuxiliaryOpticalExpansion].Valid);
        Assert.False(callerBank[(int)GuidanceChannelSlot.AuxiliaryOpticalExpansion].PrimaryDerived);
        Assert.Equal(2.5, HybridGncKernel.FuseChannels(in callerBank).TimeToGoS);

        // 5) Auxiliary t_go age guard: stale relative to newest LOS timestamp (> MaxAuxiliaryTgoAgeS)
        //    is ignored; within the age window it is accepted.
        GuidanceChannelBank staleTgoBank = default;
        staleTgoBank[(int)GuidanceChannelSlot.SecondarySeeker] = new GuidanceChannelSample
        {
            Valid = true,
            LosDirWorld = new Vec3d(0.15, 0.988686, 0.0),
            LosRateRadps = 0.01,
            AngleVarRad2 = 1e-4,
            TimestampS = 5.0,
        };
        staleTgoBank[(int)GuidanceChannelSlot.AuxiliaryOpticalExpansion] = new GuidanceChannelSample
        {
            Valid = true,
            TimeToGoS = 1.0,
            TimestampS = 4.0,
        };
        Assert.Equal(0.0, HybridGncKernel.FuseChannels(in staleTgoBank).TimeToGoS);
        staleTgoBank[(int)GuidanceChannelSlot.AuxiliaryOpticalExpansion] = new GuidanceChannelSample
        {
            Valid = true,
            TimeToGoS = 1.0,
            TimestampS = 4.7,
        };
        Assert.Equal(1.0, HybridGncKernel.FuseChannels(in staleTgoBank).TimeToGoS);
        Console.WriteLine("PHASE4D1_GATES HYBRID_TGO_STALE primaryDerivedClearedOnLockLoss=true callerOwnedPreserved=true staleAuxIgnored=true");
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
        RadiantPrimitive[] outPrims = new RadiantPrimitive[ThermalSignatureModel.MaxPrimitivesPerSource];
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

        // Near-miss beam occluded by terrain before the closest point. Clear reference first:
        // receiver at (0, 5, 5000) sits 5 m from the closest point at t = 1000 m, so the
        // off-axis aerosol scatter is strong and accepted.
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
        var scatterSpec = new LwrSpec { SensitivityThresholdWm2 = 1e-10 };
        LwrKernel.Evaluate(scatterSpec, in state, nearMissBlocked, in envHighVis, new Vec3d(0.0, 5.0, 5000.0), LevelNorth, 1.0, out LwrState clearState, out LwrDiagnostics clearDiag);
        Assert.Equal(1, clearState.ActiveCount);
        Assert.Equal(1, clearDiag.AcceptedScatter);
        Assert.True(clearState.Warnings[0].IsNearMissScatter);
        Assert.True(clearState.Warnings[0].IrradianceWm2 > 0.0);

        // Opaque wall at x = 500 lies between the laser (x = 1000) and the receiver (x = 0).
        // The new physical clamp backs the scatter point 1 cm into the clear segment
        // (x ~ 500.01, laser side), so the receiver BEHIND the opaque wall is shadowed:
        // the scatter link is rejected rather than accepted at the wall face. Before the
        // backoff the scatter point sat exactly on the wall and leaked through the strict
        // crossing test of the stub terrain.
        LwrKernel.Evaluate(scatterSpec, in state, nearMissBlocked, in wallEnv, new Vec3d(0.0, 5.0, 5000.0), LevelNorth, 1.0, out LwrState blockedState, out LwrDiagnostics blockedDiag);
        Assert.Equal(0, blockedState.ActiveCount);
        Assert.Equal(1, blockedDiag.RejectedOccluded);
        Assert.Equal(0, blockedDiag.AcceptedScatter);
        Assert.Equal(0, blockedDiag.AcceptedDirect);
        Console.WriteLine($"PHASE4D1_GATES LWR_WALL_OCCLUSION clearScatter={clearState.Warnings[0].IrradianceWm2:E3}W/m2 behindWallRejectedOccluded={blockedDiag.RejectedOccluded} behindWallActive={blockedState.ActiveCount}");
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
        // The fused covariance must be strictly below BOTH input traces (350 m^2 from slot
        // [0] and 250 m^2 from slot [2]), not merely below the weaker threshold or copied
        // from one channel. Slot [0] also carries an off-diagonal P0[0,1]=10 m^2 coupling;
        // the full 3x3 Joseph update then yields trace 141.5275 m^2 (the diagonal-only
        // hand estimate is 425/3 = 141.67 m^2; the cross term lowers it slightly).
        double inputTrace0 = multi[0].PositionCovM2.Trace;
        double inputTrace2 = multi[2].PositionCovM2.Trace;
        Assert.Equal(350.0, inputTrace0, 9);
        Assert.Equal(250.0, inputTrace2, 9);
        double fusedTrace = estMulti.FusedPositionCovM2.Trace;
        Assert.True(fusedTrace < 250.0, $"Fused covariance trace {fusedTrace} must be strictly below both input traces (350 and 250).");
        Assert.True(fusedTrace < Math.Min(inputTrace0, inputTrace2));
        Assert.InRange(fusedTrace, 141.5, 141.6);

        // The fused position is the information-weighted blend of the two channel positions,
        // strictly between them componentwise: never an overwrite by either channel.
        Vec3d pos0 = multi[0].TargetPositionEstM;
        Vec3d pos2 = multi[2].TargetPositionEstM;
        Vec3d fusedPos = estMulti.FusedPositionM;
        // With P0[0,1]=10 the gains are K = 1/59900 * [[29900, 1000], [1000, 39900]]
        // (diagonal-only would be 1/2 and 2/3), so the innovation (4, 2) yields
        // delta = (2.03005, 1.39900). Both coordinates remain strictly inside the
        // channel bracket: a pure overwrite would land exactly on 10000/10004 or 0/2.
        Assert.InRange(fusedPos.X, 10002.0, 10002.1);
        Assert.InRange(fusedPos.Y, 1.39, 1.41);
        Assert.Equal(0.0, fusedPos.Z, 12);
        Assert.True(fusedPos.X > Math.Min(pos0.X, pos2.X) && fusedPos.X < Math.Max(pos0.X, pos2.X));
        Assert.True(fusedPos.Y > Math.Min(pos0.Y, pos2.Y) && fusedPos.Y < Math.Max(pos0.Y, pos2.Y));
        Assert.True(fusedPos.Z >= Math.Min(pos0.Z, pos2.Z) && fusedPos.Z <= Math.Max(pos0.Z, pos2.Z));
        Assert.NotEqual(pos0, fusedPos);
        Assert.NotEqual(pos2, fusedPos);
        Console.WriteLine($"PHASE4D1_GATES HYBRID_FUSION inputTraces={inputTrace0:F1}/{inputTrace2:F1} fusedTrace={fusedTrace:F4} fusedPos=({fusedPos.X:F2},{fusedPos.Y:F4},{fusedPos.Z:F2}) betweenPos0Pos2=true");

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
                lrf_surface_albedo: 0.42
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
            Assert.Equal(0.42, set.Irsts["irst.simdef"].LrfSurfaceAlbedo);
            Assert.Equal(8.2e-8, set.Irsts["irst.simdef"].SensitivityThresholdWm2);
            Assert.Equal(MawsKind.IrStaring, set.MawsSystems["maws.simdef"].Kind);
            Assert.Equal(3.5e-7, MawsSpec.EffectiveDetectionThresholdWm2(set.MawsSystems["maws.simdef"]));
            Assert.Equal(0.3, set.MawsSystems["maws.simdef"].FramePeriodS);
            Assert.Equal(6, set.Lwrs["lwr.simdef"].QuadrantCount);
            Assert.True(set.Dircms["dircm_ft.simdef"].HasFineTrackCamera);
            Assert.Equal(9500.0, set.Dircms["dircm_ft.simdef"].FineTrackMaxRangeM);
            Assert.False(set.Dircms["dircm_legacy.simdef"].HasFineTrackCamera);

            // Malformed role: irst pack with non-laser LRF band must be rejected at bake/load.
            string badIrstPath = Path.Combine(tempDir, "bad_irst.yaml");
            File.WriteAllText(badIrstPath, "role: irst\nhas_lrf: true\nlrf_band: mwir_cont\n");
            Assert.Throws<InvalidDataException>(() => ConfigBaker.VerifyDirectory(tempDir));
            File.Delete(badIrstPath);

            // Malformed role: lwr pack with radiometric bands must be rejected (laser lines only).
            string badLwrPath = Path.Combine(tempDir, "bad_lwr.yaml");
            File.WriteAllText(badLwrPath, "role: lwr\nspectral_bands: [mwir_cont]\n");
            Assert.Throws<InvalidDataException>(() => ConfigBaker.VerifyDirectory(tempDir));
            File.Delete(badLwrPath);

            // Malformed role: maws look-down factor outside the documented 0.3-0.6 band.
            string badMawsPath = Path.Combine(tempDir, "bad_maws.yaml");
            File.WriteAllText(badMawsPath, "role: maws\nlook_down_clutter_factor: 0.9\n");
            Assert.Throws<InvalidDataException>(() => ConfigBaker.VerifyDirectory(tempDir));
            File.Delete(badMawsPath);

            // Fractional/overflowing integer fields must be rejected as InvalidDataException,
            // not silently truncated or surfaced as OverflowException.
            foreach ((string file, string yaml) in new[]
            {
                ("frac_maws_slots.yaml", "role: maws\nmax_threat_slots: 6.9\n"),
                ("frac_maws_hits.yaml", "role: maws\nconfirm_hits_k: 3.9\n"),
                ("frac_maws_window.yaml", "role: maws\nconfirm_window_n: 5.5\n"),
                ("huge_maws_slots.yaml", "role: maws\nmax_threat_slots: 1e30\n"),
                ("frac_lwr_quads.yaml", "role: lwr\nquadrant_count: 4.9\n"),
                ("huge_lwr_quads.yaml", "role: lwr\nquadrant_count: 1e30\n"),
            })
            {
                string badIntPath = Path.Combine(tempDir, file);
                File.WriteAllText(badIntPath, yaml);
                Assert.Throws<InvalidDataException>(() => ConfigBaker.VerifyDirectory(tempDir));
                File.Delete(badIntPath);
            }

            // Dangling mount: airframe referencing a missing irst.simdef must fail VerifyMountList.
            string danglingPath = Path.Combine(tempDir, "dangling.yaml");
            File.WriteAllText(danglingPath, """
                role: airframe
                meta: { schema_version: 1, status: draft, sources: [], estimates: ["dangling mount test"] }
                mass_kg: 1000
                inertia: { x_kg_m2: 1600, y_kg_m2: 2100, z_kg_m2: 3200 }
                maximum_thrust_n: 1800
                sensor_mounts:
                  - kind: irst
                    asset: missing-irst.simdef
                    offset_body_m: [0.0, 0.0, 0.0]
                """);
            Assert.Throws<InvalidDataException>(() => ConfigBaker.VerifyDirectory(tempDir));
            File.Delete(danglingPath);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void ValidatorsEnforceOperatingBoundsAndLrfBand()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new IrstSpec { SearchFramePeriodS = 1.0 }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new IrstSpec { SearchFramePeriodS = 4.5 }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new IrstSpec { SttRateHz = 5.0 }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new IrstSpec { SttRateHz = 35.0 }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new IrstSpec { SolarExclusionHalfAngleRad = 2.0 * Math.PI / 180.0 }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new IrstSpec { SolarExclusionHalfAngleRad = 6.0 * Math.PI / 180.0 }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new IrstSpec { LookDownClutterFactor = 0.9 }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new IrstSpec { HasLrf = true, LrfBand = SpectralBand.MwirCont }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new IrstSpec { SpectralBandMask = SpectralBandMask.Laser1064 }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new MawsSpec { MaxThreatSlots = 3 }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new MawsSpec { MaxThreatSlots = 9 }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new MawsSpec { LookDownClutterFactor = 0.2 }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new MawsSpec { LookDownClutterFactor = 0.7 }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new MawsSpec { SolarExclusionHalfAngleRad = 2.0 * Math.PI / 180.0 }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new MawsSpec { SolarExclusionHalfAngleRad = 6.0 * Math.PI / 180.0 }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new LwrSpec { SpectralBandMask = SpectralBandMask.MwirCont }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new LwrSpec { SpectralBandMask = SpectralBandMask.MwirCont | SpectralBandMask.Laser1064 }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new LwrSpec { SpectralBandMask = SpectralBandMask.Uvc }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new LwrSpec { SpectralBandMask = SpectralBandMask.None }.Validate());

        // Boundary and default values remain valid.
        new IrstSpec().Validate();
        new IrstSpec { SearchFramePeriodS = 1.5, SttRateHz = 10.0 }.Validate();
        new IrstSpec { SearchFramePeriodS = 4.0, SttRateHz = 30.0 }.Validate();
        new MawsSpec { MaxThreatSlots = 4, LookDownClutterFactor = 0.3, SolarExclusionHalfAngleRad = 3.0 * Math.PI / 180.0 }.Validate();
        new MawsSpec { MaxThreatSlots = 8, LookDownClutterFactor = 0.6, SolarExclusionHalfAngleRad = 5.0 * Math.PI / 180.0 }.Validate();
        new LwrSpec { SpectralBandMask = SpectralBandMask.Laser1064 | SpectralBandMask.Laser1540 }.Validate();
        new LwrSpec { SpectralBandMask = SpectralBandMask.AllLasers }.Validate();
    }

    [Fact]
    public void CuedBlindLrfRespectsBodyFieldOfRegard()
    {
        var spec = new IrstSpec
        {
            HasLrf = true,
            LrfBand = SpectralBand.Laser1540,
            AzimuthMinRad = -Math.PI / 3.0,
            AzimuthMaxRad = Math.PI / 3.0,
            ElevationMinRad = -Math.PI / 12.0,
            ElevationMaxRad = Math.PI / 3.0,
            SearchFramePeriodS = 2.0,
            SttRateHz = 10.0,
            SearchAngleNoiseRad = 0.0,
            SttAngleNoiseRad = 0.0,
            LrfPointingJitterRad = 0.0,
            LrfSurfaceAlbedo = 0.25,
            LrfMinReturnIrradianceWm2 = 1e-12,
        };
        OpticalEnvironment env = ClearSkyEnv(terrain: new BlockingTerrain(3500.0));
        Vec3d sensorPos = new(0.0, 0.0, 5000.0);
        var eastLevel = FrameRotation.BodyToWorld(Math.PI * 0.5, 0.0, 0.0);
        IrstState state = IrstKernel.InitializeState();

        // Cue pointing due South (180 deg) while nose is North and FOR is +-60 deg: must not fire.
        var cmdOutOfFor = new IrstCommand
        {
            Mode = IrstMode.Stt,
            CueDirectionWorld = new Vec3d(0.0, -1.0, 0.0),
            FireLrf = true,
        };
        IrstKernel.Evaluate(spec, in state, in cmdOutOfFor, ReadOnlySpan<RadiantPrimitive>.Empty, in env,
            sensorPos, LevelNorth, 2.0, 2.0, out _, out DetectionMeasurement detOut, out LaserEmission lrfOut, out IrstDiagnostics diagOut);
        Assert.True(diagOut.FrameExecuted);
        Assert.False(diagOut.LrfFired);
        Assert.False(lrfOut.Emitting);
        Assert.Equal(MeasurementMask.None, detOut.Mask);

        // Same blind cued shot aimed East inside body +-60 deg FOR hits the ridge at 3500 m.
        var cmdInFor = new IrstCommand
        {
            Mode = IrstMode.Stt,
            CueDirectionWorld = new Vec3d(1.0, 0.0, 0.0),
            FireLrf = true,
        };
        IrstKernel.Evaluate(spec, in state, in cmdInFor, ReadOnlySpan<RadiantPrimitive>.Empty, in env,
            sensorPos, eastLevel, 2.0, 2.0, out _, out DetectionMeasurement detIn, out LaserEmission lrfIn, out IrstDiagnostics diagIn);
        Assert.True(diagIn.LrfFired);
        Assert.True(lrfIn.Emitting);
        Assert.True(diagIn.LrfFalseShortReturn);
        Assert.InRange(detIn.RangeM, 3490.0, 3510.0);
    }

    [Fact]
    public void OrdnanceDynamicsConsumesHybridGncBankAndInsDrift()
    {
        SimDefSet assets = BuildAssets(("aam.simdef", DigitalHybridMissileYaml()));
        OrdnanceDefinition def = assets.Ordnances["aam.simdef"];
        IAtmosphereService atmo = assets.Atmospheres["air.simdef"];
        var setup = new OrdnanceSetup(def, atmo, "aam.simdef", "air.simdef");
        NavSensorMask installed = def.Guidance!.InstalledNavSensors;
        Assert.True((installed & NavSensorMask.ImuIns) != 0);
        Assert.True((installed & NavSensorMask.Gnss) != 0);

        var initialState = new OrdnanceState(new Vec3d(0.0, 0.0, 5000.0), new Vec3d(0.0, 250.0, 0.0), LevelNorth, default, 0.0);
        var initialGuidance = new OrdnanceGuidanceState(0, 0, 0, 0, 0, 0, 0, false, false, ActiveNavSensors: installed);
        var target = new Vec3d(0.0, 3000.0, 5000.0);

        // 1) Bearing-only launch: HasValidRangePrior == false and angle-only channel remains range-free.
        OrdnanceNavState navBo = OrdnanceNavState.CreateDefault(installed);
        navBo.JammedMask = NavSensorMask.None;
        GuidanceChannelBank bankBo = default;
        var trackAngles = OrdnanceTrackEstimate.FromAngleRate(
            new Vec3d(0.0, 1.0, 0.0), new Vec3d(0.02, 0.0, 0.0), closingSpeedMps: 500.0);
        OrdnanceGuidanceState gs = initialGuidance;
        OrdnanceState st = initialState;
        OrdnanceDynamics.StepGuided(setup, in st, in gs, in trackAngles, 0.01, 0.01, ref navBo, ref bankBo, out gs);
        Assert.True(bankBo[0].Valid);
        Assert.False(bankBo[0].HasRange);
        HybridGncEstimate estBo = HybridGncKernel.FuseChannels(in bankBo);
        Assert.False(estBo.HasValidRangePrior);
        Assert.True(gs.GuidanceInitialized);

        // 2) Earth-fixed midcourse basket + Gnss jamming: drift grows ~784 m at 300 s and
        // shifts the relative guidance LOS away from the unjammed twin.
        OrdnanceNavState navJ = OrdnanceNavState.CreateDefault(installed);
        navJ.JammedMask = NavSensorMask.Gnss;
        HybridGncKernel.StepNavState(ref navJ, 300.0);
        double drift300 = Norm(navJ.InsDriftPositionM);
        Assert.InRange(drift300, 500.0, 1000.0);
        double t300 = 300.0;
        double bgX = 3.0 * Math.PI / (180.0 * 3600.0);
        double expectedX = 0.5 * 0.01 * t300 * t300;
        double expectedY = (1.0 / 6.0) * (bgX * 9.80665) * t300 * t300 * t300;
        Assert.Equal(expectedX, navJ.InsDriftPositionM.X, 6);
        Assert.Equal(expectedY, navJ.InsDriftPositionM.Y, 6);
        var driftSamples = new List<string>();
        foreach (double dtDrift in new[] { 15.0, 60.0, 300.0 })
        {
            OrdnanceNavState navSample = OrdnanceNavState.CreateDefault(installed);
            navSample.JammedMask = NavSensorMask.Gnss;
            HybridGncKernel.StepNavState(ref navSample, dtDrift);
            driftSamples.Add($"{dtDrift:F0}s={Norm(navSample.InsDriftPositionM):F2}m({navSample.InsDriftPositionM.X:F2},{navSample.InsDriftPositionM.Y:F2})");
        }

        Console.WriteLine($"PHASE4D1_GATES INS_DRIFT free-running orthogonal bias: {string.Join(" ", driftSamples)}");

        GuidanceChannelBank basketBank = default;
        basketBank[(int)GuidanceChannelSlot.MidcourseDatalink] = new GuidanceChannelSample
        {
            Valid = true,
            HasRange = true,
            TargetPositionEstM = new Vec3d(500.0, 2150.0, 5000.0),
            PositionVarM2 = 400.0,
            PositionCovM2 = Mat3x3.Diagonal(400.0),
            LosDirWorld = new Vec3d(0.1, 0.995, 0.0),
            AngleVarRad2 = 1e-5,
        };
        var invalidTrack = default(OrdnanceTrackEstimate);
        OrdnanceNavState navClean = OrdnanceNavState.CreateDefault(installed);
        navClean.JammedMask = NavSensorMask.None;
        GuidanceChannelBank bankClean = basketBank;
        OrdnanceGuidanceState gsJ = initialGuidance with { JammedMask = (ushort)NavSensorMask.Gnss };
        OrdnanceGuidanceState gsC = initialGuidance;
        OrdnanceDynamics.StepGuided(setup, in st, in gsJ, in invalidTrack, 0.01, 0.01, ref navJ, ref basketBank, out gsJ);
        OrdnanceDynamics.StepGuided(setup, in st, in gsC, in invalidTrack, 0.01, 0.01, ref navClean, ref bankClean, out gsC);
        Assert.True(navClean.GnssAided);
        Assert.InRange(Norm(navClean.InsDriftPositionM), 0.0, 2.0);
        double cmdDiff = Math.Abs(gsJ.CmdRateYawRadps - gsC.CmdRateYawRadps) + Math.Abs(gsJ.CmdRatePitchRadps - gsC.CmdRatePitchRadps);
        Console.WriteLine($"PHASE4D1_GATES HYBRID_MIDCOURSE jammedYaw={gsJ.CmdRateYawRadps:F5} cleanYaw={gsC.CmdRateYawRadps:F5} cmdDiff={cmdDiff:F5}");
        Assert.True(cmdDiff > 1e-4, $"Expected INS drift to degrade midcourse basket guidance, cmdDiff={cmdDiff}");

        // 3) Locked terminal homing on onboard seeker is unaffected by absolute position drift.
        OrdnanceNavState navTermJ = OrdnanceNavState.CreateDefault(installed);
        navTermJ.JammedMask = NavSensorMask.Gnss;
        HybridGncKernel.StepNavState(ref navTermJ, 300.0);
        OrdnanceNavState navTermC = OrdnanceNavState.CreateDefault(installed);
        navTermC.JammedMask = NavSensorMask.None;
        GuidanceChannelBank bankTermJ = default;
        GuidanceChannelBank bankTermC = default;
        var lockedTrack = new OrdnanceTrackEstimate(true, target, new Vec3d(0.0, -200.0, 0.0), default);
        OrdnanceGuidanceState gsTJ = initialGuidance with { JammedMask = (ushort)NavSensorMask.Gnss };
        OrdnanceGuidanceState gsTC = initialGuidance;
        OrdnanceDynamics.StepGuided(setup, in st, in gsTJ, in lockedTrack, 0.01, 0.01, ref navTermJ, ref bankTermJ, out gsTJ);
        OrdnanceDynamics.StepGuided(setup, in st, in gsTC, in lockedTrack, 0.01, 0.01, ref navTermC, ref bankTermC, out gsTC);
        Assert.Equal(gsTC.CmdRatePitchRadps, gsTJ.CmdRatePitchRadps, 9);
        Assert.Equal(gsTC.CmdRateYawRadps, gsTJ.CmdRateYawRadps, 9);

        // 4) Dual-mode fallback: primary breaks lock, surviving secondary + datalink still guide.
        GuidanceChannelBank fallbackBank = default;
        fallbackBank[(int)GuidanceChannelSlot.SecondarySeeker] = new GuidanceChannelSample
        {
            Valid = true,
            HasRange = true,
            TargetPositionEstM = new Vec3d(400.0, 2600.0, 5000.0),
            PositionVarM2 = 900.0,
            PositionCovM2 = Mat3x3.Diagonal(900.0),
            LosDirWorld = new Vec3d(0.15, 0.99, 0.0),
            AngleVarRad2 = 1e-4,
        };
        fallbackBank[(int)GuidanceChannelSlot.MidcourseDatalink] = new GuidanceChannelSample
        {
            Valid = true,
            HasRange = true,
            TargetPositionEstM = new Vec3d(500.0, 2400.0, 5000.0),
            PositionVarM2 = 1600.0,
            PositionCovM2 = Mat3x3.Diagonal(1600.0),
            LosDirWorld = new Vec3d(0.18, 0.98, 0.0),
            AngleVarRad2 = 1e-5,
        };
        HybridGncEstimate fallbackEst = HybridGncKernel.FuseChannels(in fallbackBank);
        Assert.True(fallbackEst.Valid);
        Assert.True(fallbackEst.HasValidRangePrior);
        Assert.Equal(2, fallbackEst.FusedChannelCount);
        Assert.Equal(2, fallbackEst.ActiveSourceSlot);

        OrdnanceNavState navFb = OrdnanceNavState.CreateDefault(installed);
        navFb.JammedMask = NavSensorMask.Gnss;
        OrdnanceGuidanceState gsFb = initialGuidance with { JammedMask = (ushort)NavSensorMask.Gnss };
        OrdnanceDynamics.StepGuided(setup, in st, in gsFb, in lockedTrack, 0.01, 0.01, ref navFb, ref fallbackBank, out gsFb);
        Assert.True(fallbackBank[0].Valid); // primary populated from this valid track
        // Now break primary lock: slot [0] must be cleared and multi-channel guidance continues from slots [1]/[2].
        OrdnanceDynamics.StepGuided(setup, in st, in gsFb, in invalidTrack, 0.01, 0.01, ref navFb, ref fallbackBank, out gsFb);
        Assert.False(fallbackBank[0].Valid);
        Assert.True(fallbackBank[1].Valid);
        Assert.True(fallbackBank[2].Valid);
        double fallbackCmd = Math.Abs(gsFb.CmdRatePitchRadps) + Math.Abs(gsFb.CmdRateYawRadps);
        Console.WriteLine($"PHASE4D1_GATES HYBRID_FALLBACK activeSlot={fallbackEst.ActiveSourceSlot} fusedChannels={fallbackEst.FusedChannelCount} cmdAfterPrimaryBreak={fallbackCmd:F5}");
        Assert.True(fallbackCmd > 1e-6, $"Expected surviving secondary/datalink channels to keep guiding after primary lock break, cmd={fallbackCmd}");
    }

    [Fact]
    public void ModeledRangeLatencyLookDownAndBurnoutGates()
    {
        var atmo = new StubAtmosphere();
        var envAir = new OpticalEnvironment { Atmosphere = atmo, SunDirectionWorld = new Vec3d(0, -0.5, 0.5) };
        var terrain = new PlanarTerrainService(
            new TerrainBounds(-500000, -500000, 500000, 500000), 0.0, 0.0, 0.0, SurfaceMaterialId.Grassland, 0.1);
        var envTerrain = new OpticalEnvironment { Atmosphere = atmo, Terrain = terrain, SunDirectionWorld = new Vec3d(0, -0.5, 0.5) };

        // 1) IRST calibrated default threshold: AB / MIL rear-aspect look-up, head-on subsonic MIL, look-down reduction.
        var irst = new IrstSpec();
        Vec3d sensor10k = new(0, 0, 10000);
        double abRange = ScanIrstRange(irst, sensor10k, envAir, 10500.0, 0.9, ab: true, headOn: false, 250000.0);
        double milRange = ScanIrstRange(irst, sensor10k, envAir, 10500.0, 0.9, ab: false, headOn: false, 250000.0);
        double headOnRange = ScanIrstRange(irst, new Vec3d(0, 0, 3000), envAir, 3300.0, 0.8, ab: false, headOn: true, 250000.0);
        double lookDownRange = ScanIrstRange(irst, sensor10k, envTerrain, 1500.0, 0.9, ab: false, headOn: false, 250000.0);
        double lookDownReductionPct = (1.0 - (lookDownRange / milRange)) * 100.0;
        Console.WriteLine($"PHASE4D1_GATES IRST threshold={irst.SensitivityThresholdWm2:E2}: AB={abRange:F0}m MIL={milRange:F0}m headOn3k={headOnRange:F0}m lookDown={lookDownRange:F0}m reduction={lookDownReductionPct:F1}%");
        Assert.InRange(abRange, 50000.0, 110000.0);
        Assert.InRange(milRange, 30000.0, 61000.0);
        Assert.InRange(headOnRange, 15000.0, 35000.0);
        Assert.InRange(lookDownReductionPct, 40.0, 70.0);

        // 2) MAWS default thresholds and CBII confirmation latency.
        var uvc = new MawsSpec { Kind = MawsKind.UvcSolarBlind };
        double lowAltUvcRange = ScanUvcRange(uvc, new Vec3d(0, 0, 500), envAir, 500.0, 281.0, 95000.0, 0.9, 30000.0);
        double highAltUvcRange = ScanUvcRange(uvc, new Vec3d(0, 0, 10000), envAir, 10000.0, 223.0, 26500.0, 2.0, 60000.0);
        Console.WriteLine($"PHASE4D1_GATES UVC threshold={MawsSpec.EffectiveDetectionThresholdWm2(uvc):E2}: lowAlt={lowAltUvcRange:F0}m highAltSAM={highAltUvcRange:F0}m");
        Assert.InRange(lowAltUvcRange, 3000.0, 8000.0);
        Assert.InRange(highAltUvcRange, 8000.0, 15000.0);

        // UV-C burnout drop > 40 dB: coasting profile emits zero UV-C versus 25 W/sr burning.
        var burnProf = ThermalSourceProfile.DefaultRocketMotor with
        {
            PositionM = new Vec3d(0, 3000, 5000),
            BodyToWorld = LevelNorth,
            AmbientTemperatureK = 255.0,
            AmbientPressurePa = 54000.0,
            Mach = 3.0,
            LengthM = 3.0,
            FuselageRadiusM = 0.09,
            RocketMotorThrustN = 10000.0,
        };
        var coastProf = burnProf with { RocketMotorThrustN = 0.0, Mach = 3.2 };
        EvaluateRocketPrimitives(burnProf, new Vec3d(0, 0, 5000), out double burnUvc, out double burnMwir);
        EvaluateRocketPrimitives(coastProf, new Vec3d(0, 0, 5000), out double coastUvc, out double coastMwir);
        Console.WriteLine($"PHASE4D1_GATES BURNOUT UVC burn={burnUvc:F2}W/sr coast={coastUvc:F4}W/sr drop>{(burnUvc > 0 ? 10.0 * Math.Log10(burnUvc / Math.Max(1e-12, coastUvc)) : 0):F0}dB; MWIR burn={burnMwir:F1} coast={coastMwir:F1}");
        Assert.True(burnUvc > 0.0);
        Assert.True(coastUvc <= burnUvc * 1e-4);
        Assert.True(coastMwir >= 10.0 && coastMwir <= 45.0);

        var ir = new MawsSpec { Kind = MawsKind.IrStaring };
        double burningIrRange = ScanIrRange(ir, new Vec3d(0, 0, 5000), envAir, 5000.0, 255.0, 54000.0, 3.0, 10000.0, burn: true, 3.0, 0.09, 80000.0, out double latency);
        double coastAamRange = ScanIrRange(ir, new Vec3d(0, 0, 5000), envAir, 5000.0, 255.0, 54000.0, 3.2, 0.0, burn: false, 3.0, 0.09, 30000.0, out _);
        double coastSamRange = ScanIrRange(ir, new Vec3d(0, 0, 5000), envAir, 5000.0, 255.0, 54000.0, 4.2, 0.0, burn: false, 6.0, 0.20, 30000.0, out _);
        Console.WriteLine($"PHASE4D1_GATES IR threshold={MawsSpec.EffectiveDetectionThresholdWm2(ir):E2}: burning={burningIrRange:F0}m latency={latency:F1}s coastAAM={coastAamRange:F0}m coastSAM={coastSamRange:F0}m");
        Assert.InRange(burningIrRange, 15000.0, 50000.0);
        Assert.InRange(latency, 1.0, 2.5);
        Assert.InRange(coastAamRange, 3000.0, 8000.0);
        Assert.InRange(coastSamRange, 10000.0, 14000.0);
    }

    private static RadiantPrimitive[] EvaluateRocketPrimitives(ThermalSourceProfile profile, Vec3d observer, out double uvc, out double mwir)
    {
        var arr = new RadiantPrimitive[ThermalSignatureModel.MaxPrimitivesPerSource];
        int w = ThermalSignatureModel.EvaluatePrimitives(new ReadOnlySpan<ThermalSourceProfile>(new[] { profile }), observer, arr);
        uvc = 0.0;
        mwir = 0.0;
        for (int i = 0; i < w; i++)
        {
            uvc += arr[i].GetIntensityWsr(SpectralBand.Uvc);
            mwir += arr[i].GetIntensityWsr(SpectralBand.MwirCont) + arr[i].GetIntensityWsr(SpectralBand.MwirPlume);
        }

        return arr.AsSpan(0, w).ToArray();
    }

    private static double ScanUvcRange(MawsSpec spec, Vec3d sensor, OpticalEnvironment env, double alt, double temp, double pressure, double mach, double rangeMax)
    {
        double best = 0.0;
        for (double r = 250.0; r <= rangeMax; r += 250.0)
        {
            var p = ThermalSourceProfile.DefaultRocketMotor with
            {
                PositionM = new Vec3d(sensor.X, sensor.Y + r, alt),
                BodyToWorld = LevelNorth,
                AmbientTemperatureK = temp,
                AmbientPressurePa = pressure,
                Mach = mach,
                LengthM = 3.0,
                FuselageRadiusM = 0.09,
                RocketMotorThrustN = 10000.0,
            };
            var prims = EvaluateRocketPrimitives(p, sensor, out _, out _);
            MawsState state = MawsKernel.InitializeState();
            MawsKernel.Evaluate(spec, in state, prims, in env, sensor, LevelNorth, spec.FramePeriodS, spec.FramePeriodS, out state, out MawsDiagnostics diag);
            if (diag.ConfirmedCount > 0)
            {
                best = r;
            }
        }

        return best;
    }

    private static double ScanIrRange(
        MawsSpec spec,
        Vec3d sensor,
        OpticalEnvironment env,
        double alt,
        double temp,
        double pressure,
        double mach,
        double thrust,
        bool burn,
        double lengthM,
        double radiusM,
        double rangeMax,
        out double latency)
    {
        double best = 0.0;
        latency = 0.0;
        for (double r0 = 300.0; r0 <= rangeMax; r0 += r0 < 3000.0 ? 50.0 : 250.0)
        {
            MawsState state = MawsKernel.InitializeState();
            double t = 0.0;
            bool confirmed = false;
            double firstT = 0.0;
            for (int i = 0; i < 6; i++)
            {
                t += spec.FramePeriodS;
                double range = Math.Max(100.0, r0 - (600.0 * t));
                var p = ThermalSourceProfile.DefaultRocketMotor with
                {
                    PositionM = new Vec3d(sensor.X, sensor.Y + range, alt),
                    BodyToWorld = FrameRotation.BodyToWorld(Math.PI, 0.0, 0.0),
                    AmbientTemperatureK = temp,
                    AmbientPressurePa = pressure,
                    Mach = mach,
                    LengthM = lengthM,
                    FuselageRadiusM = radiusM,
                    RocketMotorThrustN = burn ? thrust : 0.0,
                };
                var prims = EvaluateRocketPrimitives(p, sensor, out _, out _);
                MawsKernel.Evaluate(spec, in state, prims, in env, sensor, LevelNorth, t, spec.FramePeriodS, out state, out MawsDiagnostics diag);
                if (diag.ConfirmedCount > 0 && !confirmed)
                {
                    confirmed = true;
                    firstT = t;
                }
            }

            if (confirmed)
            {
                best = r0;
                latency = firstT;
            }
        }

        return best;
    }

    private static double ScanIrstRange(IrstSpec spec, Vec3d sensor, OpticalEnvironment env, double targetAlt, double mach, bool ab, bool headOn, double rangeMax)
    {
        double best = 0.0;
        for (double r = 1000.0; r <= rangeMax; r += 500.0)
        {
            var p = ThermalSourceProfile.DefaultAircraft with
            {
                PositionM = new Vec3d(sensor.X, sensor.Y + r, targetAlt),
                BodyToWorld = headOn ? FrameRotation.BodyToWorld(Math.PI, 0.0, 0.0) : LevelNorth,
                AmbientTemperatureK = Math.Max(216.65, 288.15 - (0.0065 * targetAlt)),
                AmbientPressurePa = 101325.0 * Math.Exp(-targetAlt / 8500.0),
                Mach = mach,
                ThrottleLin = 1.0,
                AfterburnerOn = ab,
            };
            var arr = new RadiantPrimitive[ThermalSignatureModel.MaxPrimitivesPerSource];
            int w = ThermalSignatureModel.EvaluatePrimitives(new ReadOnlySpan<ThermalSourceProfile>(new[] { p }), sensor, arr);
            IrstState state = IrstKernel.InitializeState(123UL);
            var cmd = new IrstCommand { Mode = IrstMode.Search };
            IrstKernel.Evaluate(spec, in state, in cmd, arr.AsSpan(0, w), in env, sensor, LevelNorth, spec.SearchFramePeriodS, spec.SearchFramePeriodS, out _, out _, out _, out IrstDiagnostics diag);
            if (diag.Detected)
            {
                best = r;
            }
        }

        return best;
    }

    [Fact]
    public void SimWorldCausalMawsToDircmCueingAndPrePostHandoffBurnout()
    {
        // Post-handoff burnout with fine-track camera holds engagement; without it, drops.
        // denseCloud installs an opaque cloud deck after early handoff, so the fine-track
        // camera must reject the obscured target and release engagement instead of holding.
        bool EverEngaged(bool fineCamera, bool denseCloud = false)
        {
            SimDefSet assets = BuildAssets(
                ("airframe.simdef", AirframeMawsDircmYaml(fineCamera)),
                ("maws_uvc.simdef", MawsUvcYaml()),
                ("dircm.simdef", DircmYaml(fineCamera)),
                ("missile.simdef", UnguidedMissileYaml(burnTimeS: 1.0)));
            var world = SimWorld.CreateMultiBody(0.01, 7UL, 8, 64, assets.ConfigSetHash);
            var airInit = new FlightState(new Vec3d(0.0, 0.0, 5000.0), default, LevelNorth, default);
            EntityHandle air = world.SpawnAirframe(assets, "airframe.simdef", "air.simdef", null, in airInit, faction: 1);
            world.SetAirframeInput(air, new PlayerInput { ThrottleLin = 0.05 });
            var misInit = new OrdnanceState(new Vec3d(0.0, 3000.0, 5000.0), new Vec3d(0.0, -220.0, 0.0),
                FrameRotation.BodyToWorld(Math.PI, 0.0, 0.0), default, 0.0);
            world.SpawnOrdnance(assets, "missile.simdef", "air.simdef", in misInit, faction: 2);
            PlayerInput input = new() { ThrottleLin = 0.05 };

            bool engagedAtEarly = false;
            int firstEngagedTick = -1;
            for (int i = 0; i < 40; i++)
            {
                SimWorld.AdvanceSteps(ref world, in input, 1, 0.01);
                if (world.TryGetDircmState(air, out DircmState st) && st.Engaged)
                {
                    engagedAtEarly = true;
                    if (firstEngagedTick < 0)
                    {
                        firstEngagedTick = i + 1;
                    }
                }
            }

            if (denseCloud)
            {
                var clouds = new CloudVolumeField(8);
                clouds.Add(new Vec3d(-800.0, 1400.0, 4400.0), new Vec3d(800.0, 2000.0, 5600.0), 0.5);
                world.SetEoIrCloudField(clouds);
            }

            // Run past burnout (t = 1.0 s) and MAWS timeout (drop 0.6 s).
            SimWorld.AdvanceSteps(ref world, in input, 200, 0.01);
            world.TryGetDircmState(air, out DircmState late);
            world.TryGetDircmBeam(air, out DircmBeam lateBeam);
            Console.WriteLine($"PHASE4D1_GATES CAUSAL_DIRCM fineCamera={fineCamera} denseCloud={denseCloud}: firstEngagedTick={firstEngagedTick} early={engagedAtEarly} lateEngaged={late.Engaged} lateEmitting={lateBeam.Emitting}");
            if (fineCamera)
            {
                Assert.True(engagedAtEarly, "Expected UVC MAWS to cue DIRCM while motor burns.");
                if (denseCloud)
                {
                    Assert.False(late.Engaged, "Dense cloud optical depth on the fine-track camera path must release DIRCM engagement.");
                    Assert.False(lateBeam.Emitting);
                }
                else
                {
                    Assert.True(late.Engaged && lateBeam.Emitting, "Expected fine-track camera to hold DIRCM engagement after motor burnout.");
                }
            }
            else
            {
                Assert.False(late.Engaged, "Expected DIRCM engagement to drop after UV-C MAWS timeout without fine-track camera.");
                Assert.False(lateBeam.Emitting);
            }

            return engagedAtEarly || late.Engaged;
        }

        Assert.True(EverEngaged(fineCamera: true));
        Assert.True(EverEngaged(fineCamera: true, denseCloud: true));
        Assert.True(EverEngaged(fineCamera: false));

        // Pre-handoff burnout: motor burns out (0.1 s) before the first UV-C MAWS frame (0.3 s),
        // so MAWS never confirms and DIRCM never engages.
        SimDefSet preAssets = BuildAssets(
            ("airframe.simdef", AirframeMawsDircmYaml(fineCamera: true)),
            ("maws_uvc.simdef", MawsUvcYaml(framePeriodS: 0.3)),
            ("dircm.simdef", DircmYaml(fineCamera: true)),
            ("missile.simdef", UnguidedMissileYaml(burnTimeS: 0.1)));
        var preWorld = SimWorld.CreateMultiBody(0.01, 9UL, 8, 64, preAssets.ConfigSetHash);
        var preAirInit = new FlightState(new Vec3d(0.0, 0.0, 5000.0), default, LevelNorth, default);
        EntityHandle preAir = preWorld.SpawnAirframe(preAssets, "airframe.simdef", "air.simdef", null, in preAirInit, faction: 1);
        preWorld.SetAirframeInput(preAir, new PlayerInput { ThrottleLin = 0.05 });
        var preMisInit = new OrdnanceState(new Vec3d(0.0, 3000.0, 5000.0), new Vec3d(0.0, -220.0, 0.0),
            FrameRotation.BodyToWorld(Math.PI, 0.0, 0.0), default, 0.0);
        preWorld.SpawnOrdnance(preAssets, "missile.simdef", "air.simdef", in preMisInit, faction: 2);
        bool preEngaged = false;
        PlayerInput preInput = new() { ThrottleLin = 0.05 };
        for (int i = 0; i < 100; i++)
        {
            SimWorld.AdvanceSteps(ref preWorld, in preInput, 1, 0.01);
            if (preWorld.TryGetDircmState(preAir, out DircmState st) && st.Engaged)
            {
                preEngaged = true;
            }
        }

        Console.WriteLine($"PHASE4D1_GATES CAUSAL_DIRCM preHandoffBurnoutEngaged={preEngaged}");
        Assert.False(preEngaged, "Pre-handoff motor burnout must prevent UV-C MAWS confirmation and DIRCM engagement.");
    }

    [Fact]
    public void SimWorldZeroAllocAndDeterministicHashParity()
    {
        SimDefSet assets = BuildAssets(
            ("airframe_a.simdef", RichAirframeYaml("maws_ir.simdef")),
            ("airframe_b.simdef", RichAirframeYaml("maws_uvc.simdef")),
            ("irst.simdef", """
                role: irst
                has_lrf: true
                lrf_band: laser_1540
                search_frame_period_s: 2.0
                stt_rate_hz: 20.0
                lrf_cooldown_s: 0.25
                """),
            ("maws_ir.simdef", """
                role: maws
                kind: ir_staring
                frame_period_s: 0.2
                drop_timeout_s: 0.6
                confirm_hits_k: 2
                confirm_window_n: 3
                detection_threshold_wm2: 1e-12
                """),
            ("maws_uvc.simdef", MawsUvcYaml(framePeriodS: 0.2)),
            ("lwr.simdef", """
                role: lwr
                quadrant_count: 4
                sensitivity_threshold_wm2: 1e-9
                """),
            ("dircm.simdef", DircmYaml(fineCamera: true)),
            ("missile.simdef", DigitalHybridMissileYaml()));

        SimWorld worldA = SimWorld.CreateMultiBody(0.01, 42UL, 16, 64, assets.ConfigSetHash);
        SimWorld worldB = SimWorld.CreateMultiBody(0.01, 42UL, 16, 64, assets.ConfigSetHash);

        static void SetupWorld(SimWorld world, SimDefSet assets, out EntityHandle airA, out EntityHandle airB, out EntityHandle missile)
        {
            var aInit = new FlightState(new Vec3d(0.0, 0.0, 5000.0), new Vec3d(0.0, 180.0, 0.0), LevelNorth, default);
            var bInit = new FlightState(new Vec3d(400.0, 1000.0, 5000.0), new Vec3d(0.0, 180.0, 0.0), LevelNorth, default);
            airA = world.SpawnAirframe(assets, "airframe_a.simdef", "air.simdef", null, in aInit, faction: 1);
            airB = world.SpawnAirframe(assets, "airframe_b.simdef", "air.simdef", null, in bInit, faction: 1);
            var mInit = new OrdnanceState(new Vec3d(0.0, 3200.0, 5000.0), new Vec3d(0.0, -320.0, 0.0),
                FrameRotation.BodyToWorld(Math.PI, 0.0, 0.0), default, 0.0);
            missile = world.SpawnOrdnance(assets, "missile.simdef", "air.simdef", in mInit, faction: 2);

            world.SetAirframeInput(airA, new PlayerInput { ThrottleLin = 0.8 });
            world.SetAirframeInput(airB, new PlayerInput { ThrottleLin = 0.8 });
            world.SetIrstCommand(airA, new IrstCommand { Mode = IrstMode.Stt, CueDirectionWorld = new Vec3d(0.0, 1.0, 0.0), FireLrf = true });

            var secondary = new GuidanceChannelSample
            {
                Valid = true,
                HasRange = true,
                TargetPositionEstM = new Vec3d(0.0, 850.0, 5000.0),
                PositionVarM2 = 400.0,
                PositionCovM2 = Mat3x3.Diagonal(400.0),
                LosDirWorld = new Vec3d(0.0, 1.0, 0.0),
                AngleVarRad2 = 1e-5,
            };
            var datalink = new GuidanceChannelSample
            {
                Valid = true,
                HasRange = true,
                TargetPositionEstM = new Vec3d(0.0, 900.0, 5000.0),
                PositionVarM2 = 900.0,
                PositionCovM2 = Mat3x3.Diagonal(900.0),
                LosDirWorld = new Vec3d(0.0, 1.0, 0.0),
                AngleVarRad2 = 1e-5,
            };
            world.SetGuidanceChannelSample(missile, GuidanceChannelSlot.SecondarySeeker, in secondary);
            world.SetGuidanceChannelSample(missile, GuidanceChannelSlot.MidcourseDatalink, in datalink);
            world.SetOrdnanceNavJammedMask(missile, NavSensorMask.Gnss);
        }

        SetupWorld(worldA, assets, out EntityHandle airA, out EntityHandle airB, out EntityHandle missileA);
        SetupWorld(worldB, assets, out _, out _, out _);
        PlayerInput input = new() { ThrottleLin = 0.8 };

        // Warm up and prove every Phase 4D-1 subsystem actually ran during the measured window.
        // Commanding fire each tick keeps LRF pulses arriving at the co-altitude wingman's LWR.
        bool sawLaser = false;
        bool sawLwrWarning = false;
        bool sawSelfLwrWarning = false;
        bool sawMawsConfirm = false;
        bool sawDircmEmit = false;
        MawsDiagnostics lastMawsDiag = default;
        int activeMawsSlots = 0;
        int firstLaserTick = -1;
        int firstLwrTick = -1;
        int firstMawsConfirmTick = -1;
        int firstDircmTick = -1;
        for (int i = 0; i < 120; i++)
        {
            SimWorld.AdvanceSteps(ref worldA, in input, 1, 0.01);
            SimWorld.AdvanceSteps(ref worldB, in input, 1, 0.01);
            if (worldA.LaserBusCount > 0)
            {
                sawLaser = true;
                if (firstLaserTick < 0)
                {
                    firstLaserTick = i + 1;
                }
            }

            if (worldA.TryGetLwrState(airB, out LwrState ls, out _) && ls.ActiveCount > 0)
            {
                sawLwrWarning = true;
                if (firstLwrTick < 0)
                {
                    firstLwrTick = i + 1;
                }
            }

            if (worldA.TryGetLwrState(airA, out LwrState selfLs, out _) && selfLs.ActiveCount > 0)
            {
                sawSelfLwrWarning = true;
            }

            if (worldA.TryGetMawsState(airA, out MawsState ms, out MawsDiagnostics md))
            {
                lastMawsDiag = md;
                activeMawsSlots = 0;
                for (int s = 0; s < 8; s++)
                {
                    if (ms.Slots[s].Active)
                    {
                        activeMawsSlots++;
                    }
                }

                if (md.ConfirmedCount > 0)
                {
                    sawMawsConfirm = true;
                    if (firstMawsConfirmTick < 0)
                    {
                        firstMawsConfirmTick = i + 1;
                    }
                }
            }

            if (worldA.TryGetDircmBeam(airA, out DircmBeam db) && db.Emitting)
            {
                sawDircmEmit = true;
                if (firstDircmTick < 0)
                {
                    firstDircmTick = i + 1;
                }
            }
        }

        Console.WriteLine($"PHASE4D1_GATES WORLD_WARMUP firstLaserTick={firstLaserTick} firstLwrTick={firstLwrTick} firstMawsConfirmTick={firstMawsConfirmTick} firstDircmTick={firstDircmTick} mawsActiveSlots={activeMawsSlots}");
        Assert.True(sawLaser, "Expected active IRST LRF emission on the shared laser bus.");
        Assert.True(sawMawsConfirm, $"Expected MAWS threat confirmation (eval={lastMawsDiag.EvaluatedPrimitives}, rejFor={lastMawsDiag.RejectedFor}, rejThr={lastMawsDiag.RejectedThreshold}, rejCbii={lastMawsDiag.RejectedCbii}, activeSlots={activeMawsSlots}, confirmed={lastMawsDiag.ConfirmedCount}).");
        Assert.True(sawDircmEmit, "Expected causal MAWS -> DIRCM emission.");
        Assert.True(sawLwrWarning, "Expected wingman LWR warning from the LRF/designator laser bus.");
        Assert.False(sawSelfLwrWarning, "Co-mounted LWR must not report its own host's LRF emission.");

        long beforeBytes = GC.GetAllocatedBytesForCurrentThread();
        int gen0Before = GC.CollectionCount(0);
        for (int i = 0; i < 1000; i++)
        {
            SimWorld.AdvanceSteps(ref worldA, in input, 1, 0.01);
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - beforeBytes;
        int gen0Delta = GC.CollectionCount(0) - gen0Before;
        Assert.Equal(0L, allocated);
        Assert.Equal(0, gen0Delta);

        // Check state advanced: hybrid-GNC fused channels and free-running INS drift are live.
        Assert.True(worldA.TryGetOrdnanceNavState(missileA, out OrdnanceNavState navOut));
        Assert.True(navOut.FreeRunningTimeS > 10.0);
        Assert.True(Norm(navOut.InsDriftPositionM) > 0.0);
        Assert.True(worldA.TryGetHybridGncEstimate(missileA, out HybridGncEstimate estOut));
        Assert.True(estOut.Valid && estOut.HasValidRangePrior);
        Assert.True(estOut.FusedChannelCount >= 2);
        Console.WriteLine($"PHASE4D1_GATES WORLD_HYBRID freeRunning={navOut.FreeRunningTimeS:F2}s drift={Norm(navOut.InsDriftPositionM):F2}m fusedChannels={estOut.FusedChannelCount} activeSlot={estOut.ActiveSourceSlot}");

        for (int i = 0; i < 1000; i++)
        {
            SimWorld.AdvanceSteps(ref worldB, in input, 1, 0.01);
        }

        byte[] hashA = new byte[32];
        byte[] hashB = new byte[32];
        SimWorld.ComputeStateHash(in worldA, hashA);
        SimWorld.ComputeStateHash(in worldB, hashB);
        Assert.Equal(hashA, hashB);

        // Clone/snapshot parity for all Phase 4D-1 state.
        SimWorld scratch = SimWorld.CreateMultiBody(0.01, 0UL, 16, 64, assets.ConfigSetHash);
        SimWorld.CloneForScratch(in worldA, ref scratch);
        byte[] cloneHash = new byte[32];
        SimWorld.ComputeStateHash(in scratch, cloneHash);
        Assert.Equal(hashA, cloneHash);
        SimSnapshot snapshot = SimWorld.CaptureSnapshot(in worldA);
        Assert.True(SimWorld.TryRestoreSnapshot(in snapshot, ref scratch));
        byte[] restoredHash = new byte[32];
        SimWorld.ComputeStateHash(in scratch, restoredHash);
        Assert.Equal(hashA, restoredHash);

        // IRST commanded state (cue direction, fire command, mode) must be covered by the
        // multi-body hash even when the last evaluated mode is unchanged.
        Assert.True(SimWorld.TryRestoreSnapshot(in snapshot, ref scratch));
        scratch.SetIrstCommand(airA, new IrstCommand { Mode = IrstMode.Stt, CueDirectionWorld = new Vec3d(0.0, 1.0, 0.0), FireLrf = false });
        byte[] fireOffHash = new byte[32];
        SimWorld.ComputeStateHash(in scratch, fireOffHash);
        Assert.False(hashA.AsSpan().SequenceEqual(fireOffHash), "Changing IRST FireLrf must change the multi-body state hash.");
        Assert.True(SimWorld.TryRestoreSnapshot(in snapshot, ref scratch));
        scratch.SetIrstCommand(airA, new IrstCommand { Mode = IrstMode.Stt, CueDirectionWorld = new Vec3d(0.25, 1.0, 0.0), FireLrf = true });
        byte[] cueHash = new byte[32];
        SimWorld.ComputeStateHash(in scratch, cueHash);
        Assert.False(hashA.AsSpan().SequenceEqual(cueHash), "Changing IRST CueDirectionWorld must change the multi-body state hash.");
        Console.WriteLine("PHASE4D1_GATES IRST_CMD_HASH fireLrfDivergence=true cueDivergence=true");
    }

    [Fact]
    public void RealPlanarTerrainIrstLrfCuedBlindShotReportsSlopeReturnAndBackoffProbe()
    {
        // Real planar terrain rising east at 1.25 m per metre (z = 1.25 * x). The sensor at
        // (0, 0, 5000) is 5000 m above the surface; an STT cued blind LRF shot due East at
        // 5000 m altitude intersects the slope at x = 4000 m (z = 5000 m, optical curvature
        // brings the hit a few metres nearer). All ray endpoints stay inside the bounds.
        const double slope = 1.25;
        var terrain = new PlanarTerrainService(
            new TerrainBounds(-50000.0, -50000.0, 50000.0, 50000.0), 0.0, slope, 0.0, SurfaceMaterialId.Grassland, 0.1);
        OpticalEnvironment env = ClearSkyEnv(terrain: terrain);
        Vec3d sensorPos = new(0.0, 0.0, 5000.0);
        Quatd eastLevel = FrameRotation.BodyToWorld(Math.PI * 0.5, 0.0, 0.0);
        var spec = new IrstSpec
        {
            HasLrf = true,
            LrfBand = SpectralBand.Laser1540,
            LrfMaxRangeM = 20000.0,
            LrfMinReturnIrradianceWm2 = 1e-12,
            LrfPointingJitterRad = 0.0,
            LrfSurfaceAlbedo = 0.25,
            SearchFramePeriodS = 2.0,
            SttRateHz = 10.0,
            SearchAngleNoiseRad = 0.0,
            SttAngleNoiseRad = 0.0,
            AzimuthMinRad = -Math.PI / 3.0,
            AzimuthMaxRad = Math.PI / 3.0,
            ElevationMinRad = -Math.PI / 12.0,
            ElevationMaxRad = Math.PI / 3.0,
        };
        Vec3d rayEnd = new(sensorPos.X + spec.LrfMaxRangeM, sensorPos.Y, sensorPos.Z);
        Assert.InRange(sensorPos.X, terrain.Bounds.MinXM, terrain.Bounds.MaxXM);
        Assert.InRange(sensorPos.Y, terrain.Bounds.MinYM, terrain.Bounds.MaxYM);
        Assert.InRange(rayEnd.X, terrain.Bounds.MinXM, terrain.Bounds.MaxXM);
        Assert.InRange(rayEnd.Y, terrain.Bounds.MinYM, terrain.Bounds.MaxYM);
        TerrainRayHit expectedHit = terrain.RaycastLos(sensorPos, rayEnd, HorizonModel.OpticalGeometric);
        Assert.True(expectedHit.Occluded);
        Assert.InRange(expectedHit.HitPosM.X, 3988.0, 4001.0);
        Assert.InRange(expectedHit.HitDistanceM, 3990.0, 4000.0);
        Assert.InRange(expectedHit.HitPosM.Z, 4985.0, 5001.0);

        // Root cause of the earlier failure: probing the optical path to the exact terrain hit
        // point self-occludes on PlanarTerrainService's tangency tolerance (clearance 0), so
        // the return would be zero and the real short return silently dropped.
        OpticalPathResult atExactHit = OpticalPathIntegrator.Evaluate(in env, new OpticalPathRequest
        {
            FromM = sensorPos,
            ToM = expectedHit.HitPosM,
            Bands = SpectralBands.ToMask(SpectralBand.Laser1540),
        });
        Assert.True(atExactHit.Occluded);
        Assert.Equal(OpticalObstruction.Terrain, atExactHit.Obstruction);
        // ...while 1 cm back along the ray the clear segment transmits.
        Vec3d probe = new(sensorPos.X + (expectedHit.HitDistanceM - 0.01), 0.0, sensorPos.Z);
        OpticalPathResult atProbe = OpticalPathIntegrator.Evaluate(in env, new OpticalPathRequest
        {
            FromM = sensorPos,
            ToM = probe,
            Bands = SpectralBands.ToMask(SpectralBand.Laser1540),
        });
        Assert.False(atProbe.Occluded);
        Assert.True(atProbe.GetTransmittanceLin(SpectralBand.Laser1540) > 0.5);

        var cmd = new IrstCommand { Mode = IrstMode.Stt, CueDirectionWorld = new Vec3d(1.0, 0.0, 0.0), FireLrf = true };
        IrstState state = IrstKernel.InitializeState();
        IrstKernel.Evaluate(spec, in state, in cmd, ReadOnlySpan<RadiantPrimitive>.Empty, in env, sensorPos, eastLevel, 2.0, 2.0,
            out IrstState next, out DetectionMeasurement det, out LaserEmission lrf, out IrstDiagnostics diag);
        Assert.True(diag.FrameExecuted);
        Assert.True(diag.LrfFired);
        Assert.True(lrf.Emitting);
        Assert.Equal(SpectralBand.Laser1540, lrf.Band);
        Assert.False(diag.LrfMissedTarget);
        Assert.True(diag.LrfFalseShortReturn);
        Assert.True(next.LrfFalseShortReturn);
        Assert.True((det.Mask & MeasurementMask.Range) != 0);
        Assert.Equal(expectedHit.HitDistanceM, det.RangeM);
        Assert.InRange(det.RangeM, 3990.0, 4005.0);
        Assert.InRange(det.AzRad, -1e-9, 1e-9);
        Assert.InRange(det.ElRad, -1e-9, 1e-9);
        Console.WriteLine($"PHASE4D1_GATES IRST_REAL_TERRAIN hitDist={expectedHit.HitDistanceM:F3}m hitX={expectedHit.HitPosM.X:F3}m hitZ={expectedHit.HitPosM.Z:F3}m reportedRange={det.RangeM:F3}m exactPointOccluded={atExactHit.Occluded} probeTau={atProbe.GetTransmittanceLin(SpectralBand.Laser1540):F4}");
    }

    [Fact]
    public void RealPlanarTerrainLwrTerrainClampedNearMissScatterIsAccepted()
    {
        // Steep planar hillside z = x (45 deg). A laser at (0, 0, 100) fires up-slope at half
        // the hill gradient (dz/dx = 0.5). It enters the hillside at G ~ (200, 0, 200) before
        // reaching the closest approach to the receiver R = (220, 5, 230): the unoccluded
        // closest point lies ~14 m underground, so the near-miss scatter is clamped to the
        // terrain face 1 cm into the clear segment. All endpoints are inside the bounds and
        // both the origin and receiver sit above the surface.
        var terrain = new PlanarTerrainService(
            new TerrainBounds(-50000.0, -50000.0, 50000.0, 50000.0), 0.0, 1.0, 0.0, SurfaceMaterialId.Grassland, 0.1);
        Vec3d receiverPos = new(220.0, 5.0, 230.0);
        Assert.True(receiverPos.Z > receiverPos.X + 1.0, "Receiver must sit above the z = x hillside.");
        Vec3d origin = new(0.0, 0.0, 100.0);
        Vec3d dirRaw = new(1.0, 0.0, 0.5);
        double dirLen = Math.Sqrt(DotProduct(dirRaw, dirRaw));
        Vec3d dir = new(dirRaw.X / dirLen, dirRaw.Y / dirLen, dirRaw.Z / dirLen);
        OpticalEnvironment terrainEnv = ClearSkyEnv(visibilityKm: 23.0, terrain: terrain);
        OpticalEnvironment clearEnv = ClearSkyEnv(visibilityKm: 23.0);
        LaserEmission beam = new()
        {
            Emitting = true,
            OriginM = origin,
            DirectionWorld = dir,
            Band = SpectralBand.Laser1064,
            PeakPowerW = 1e6,
            DivergenceRad = 0.002,
            PrfHz = 15.0,
        };
        var spec = new LwrSpec { SensitivityThresholdWm2 = 1e-8 };
        LwrState state = LwrKernel.InitializeState();
        LwrKernel.Evaluate(spec, in state, new[] { beam }, in terrainEnv, receiverPos, LevelNorth, 1.0, out LwrState blockedState, out LwrDiagnostics blockedDiag);
        LwrKernel.Evaluate(spec, in state, new[] { beam }, in clearEnv, receiverPos, LevelNorth, 1.0, out LwrState clearState, out LwrDiagnostics clearDiag);

        Assert.Equal(1, blockedDiag.AcceptedScatter);
        Assert.Equal(0, blockedDiag.RejectedOccluded);
        Assert.Equal(0, blockedDiag.AcceptedDirect);
        Assert.Equal(1, blockedState.ActiveCount);
        LwrWarning blocked = blockedState.Warnings[0];
        Assert.True(blocked.Valid && blocked.IsNearMissScatter);
        Assert.Equal(SpectralBand.Laser1064, blocked.Band);
        Assert.Equal(LwrSignalClass.Designator, blocked.SignalClass);
        Assert.True(blocked.IrradianceWm2 > 1e-8);

        // Same beam and receiver with no terrain: the ray reaches its true closest approach
        // 18.6 m from the receiver, nearer than the terrain-clamped scatter point 36.4 m from
        // the receiver. Both are accepted; the clamped value is strictly weaker yet the same
        // order (beta/tau terms), which a rejected/zero clamp could never satisfy.
        Assert.Equal(1, clearDiag.AcceptedScatter);
        Assert.Equal(1, clearState.ActiveCount);
        Assert.True(clearState.Warnings[0].IsNearMissScatter);
        Assert.True(blocked.IrradianceWm2 < clearState.Warnings[0].IrradianceWm2,
            $"Terrain-clamped scatter ({blocked.IrradianceWm2:E3}) should be weaker than unclamped closest-approach scatter ({clearState.Warnings[0].IrradianceWm2:E3}).");
        Assert.True(blocked.IrradianceWm2 > clearState.Warnings[0].IrradianceWm2 * 0.1,
            $"Terrain-clamped scatter ({blocked.IrradianceWm2:E3}) should remain the same order as the unclamped reference ({clearState.Warnings[0].IrradianceWm2:E3}); a rejected/zero clamp would fall far below.");

        // Independent geometry check of the clamp: the production scatter point is the terrain
        // hit backed 1 cm into the clear segment, so the receiver miss distance is ~36.4 m
        // (not 18.6 m) and irradiance follows P * beta * gain * tau1 * tau2 / (4 pi miss^2).
        double tStar = ((receiverPos.X - origin.X) * dir.X) + ((receiverPos.Y - origin.Y) * dir.Y) + ((receiverPos.Z - origin.Z) * dir.Z);
        Vec3d closestPoint = new(origin.X + (dir.X * tStar), origin.Y, origin.Z + (dir.Z * tStar));
        Assert.InRange(closestPoint.Z, 211.0, 214.5);
        Assert.True(closestPoint.Z < closestPoint.X, "Unoccluded closest point must lie under the hillside.");
        TerrainRayHit hit = terrain.RaycastLos(origin, closestPoint, HorizonModel.OpticalGeometric);
        Assert.True(hit.Occluded);
        Assert.InRange(hit.HitDistanceM, 220.0, 225.0);
        double tScatter = hit.HitDistanceM - 0.01;
        Vec3d scatterPoint = new(origin.X + (dir.X * tScatter), origin.Y, origin.Z + (dir.Z * tScatter));
        double missM = Norm(new Vec3d(receiverPos.X - scatterPoint.X, receiverPos.Y - scatterPoint.Y, receiverPos.Z - scatterPoint.Z));
        Assert.InRange(missM, 36.0, 36.8);
        double beta = 0.10 / 1000.0 * Math.Exp(-scatterPoint.Z / 1500.0);
        OpticalPathResult leg1 = OpticalPathIntegrator.Evaluate(in terrainEnv, new OpticalPathRequest { FromM = origin, ToM = scatterPoint, Bands = SpectralBands.ToMask(SpectralBand.Laser1064) });
        OpticalPathResult leg2 = OpticalPathIntegrator.Evaluate(in terrainEnv, new OpticalPathRequest { FromM = scatterPoint, ToM = receiverPos, Bands = SpectralBands.ToMask(SpectralBand.Laser1064) });
        Assert.False(leg1.Occluded);
        Assert.False(leg2.Occluded);
        double expectedIrr = (beam.PeakPowerW * beta * spec.AerosolScatterGain * leg1.GetTransmittanceLin(SpectralBand.Laser1064) * leg2.GetTransmittanceLin(SpectralBand.Laser1064)) / (4.0 * Math.PI * missM * missM);
        Assert.InRange(blocked.IrradianceWm2 / expectedIrr, 0.999, 1.001);
        Console.WriteLine($"PHASE4D1_GATES LWR_CLAMP terrainHit={hit.HitDistanceM:F3}m clampMiss={missM:F3}m clearMiss=18.6m terrainScatter={blocked.IrradianceWm2:E3}W/m2 clearScatter={clearState.Warnings[0].IrradianceWm2:E3}W/m2 ratio={blocked.IrradianceWm2 / clearState.Warnings[0].IrradianceWm2:F3}");
    }

    [Fact]
    public void IrstLrfDenseCloudFalseShortReturnClearSkyHitAndJitterMiss()
    {
        IrstSpec MakeSpec(double jitterRad) => new()
        {
            HasLrf = true,
            LrfBand = SpectralBand.Laser1540,
            LrfMaxRangeM = 20000.0,
            LrfMinReturnIrradianceWm2 = 1e-12,
            LrfPointingJitterRad = jitterRad,
            LrfSurfaceAlbedo = 0.25,
            LrfCooldownS = 0.5,
            SensitivityThresholdWm2 = 1e-12,
            SearchFramePeriodS = 2.0,
            SttRateHz = 20.0,
            SearchAngleNoiseRad = 0.0,
            SttAngleNoiseRad = 0.0,
        };
        IrstSpec spec = MakeSpec(0.0);
        Vec3d sensorPos = new(0.0, 0.0, 5000.0);
        var targetPos = new Vec3d(0.0, 10000.0, 5000.0);
        RadiantPrimitive[] target = { MakePrimitive(targetPos, SpectralBand.MwirCont, 500.0, areaM2: 4.0, radiusM: 1.0) };
        var cmd = new IrstCommand { Mode = IrstMode.Stt, CueDirectionWorld = new Vec3d(0.0, 1.0, 0.0), FireLrf = true };

        // 1) Clear sky, valid target hit: range ~ target range, Range mask bit set, neither
        //    false-short nor miss flags are raised.
        OpticalEnvironment clearEnv = ClearSkyEnv(visibilityKm: 23.0);
        IrstState s0 = IrstKernel.InitializeState();
        IrstKernel.Evaluate(spec, in s0, in cmd, target, in clearEnv, sensorPos, LevelNorth, 2.0, 2.0,
            out IrstState sClear, out DetectionMeasurement detClear, out LaserEmission lrfClear, out IrstDiagnostics diagClear);
        Assert.True(diagClear.FrameExecuted);
        Assert.True(diagClear.Detected);
        Assert.True(diagClear.LrfFired);
        Assert.True(lrfClear.Emitting);
        Assert.Equal(SpectralBand.Laser1540, lrfClear.Band);
        Assert.False(diagClear.LrfFalseShortReturn);
        Assert.False(diagClear.LrfMissedTarget);
        Assert.False(sClear.LrfFalseShortReturn);
        Assert.True((detClear.Mask & MeasurementMask.Range) != 0);
        Assert.True((detClear.Mask & MeasurementMask.Azimuth) != 0);
        Assert.Equal(10000.0, detClear.RangeM, 6);
        Assert.InRange(detClear.AzRad, -1e-9, 1e-9);
        Assert.InRange(detClear.ElRad, -1e-9, 1e-9);

        // 2) Dense cloud deck between the sensor (y=0) and target (y=10000): 800 m thick,
        //    LWC 1e-4 kg/m^3 -> Laser1540 optical depth 7.5 over the 500 m probe window
        //    (>= EarlyExitOpticalDepth 6.9), while remaining MWIR-transmissive enough for
        //    the IRST to still resolve the target behind it. The LRF range is then the
        //    cloud-face backscatter (~3000 m), flagged as a false short return.
        var deck = new CloudVolumeField(4);
        deck.Add(new Vec3d(-5000.0, 3000.0, 4500.0), new Vec3d(5000.0, 3800.0, 5500.0), 1.0e-4);
        OpticalEnvironment cloudEnv = ClearSkyEnv(visibilityKm: 23.0, clouds: deck);
        OpticalPathResult targetPath = OpticalPathIntegrator.Evaluate(in cloudEnv, new OpticalPathRequest
        {
            FromM = sensorPos,
            ToM = targetPos,
            Bands = SpectralBandMask.MwirCont | SpectralBandMask.MwirPlume,
            Target = target[0],
        });
        Assert.True(targetPath.CloudOpticalDepth > 6.9, $"Expected dense cloud along the target path, got depth {targetPath.CloudOpticalDepth}.");
        Assert.InRange(targetPath.GetTransmittanceLin(SpectralBand.MwirCont), 1e-4, 2e-3);
        Assert.False(targetPath.Occluded);
        double probeDepth = deck.ComputeOpticalDepth(sensorPos, new Vec3d(0.0, 3500.0, 5000.0), SpectralBand.Laser1540);
        Assert.True(probeDepth >= CloudVolumeField.EarlyExitOpticalDepth, $"LRF cloud probe depth {probeDepth} should reach the dense-cloud gate.");
        Assert.True(deck.TryFindFirstCloudEntry(sensorPos, new Vec3d(0.0, 1.0, 0.0), 10000.0, out double entryM));
        Assert.InRange(entryM, 2990.0, 3010.0);
        IrstState c0 = IrstKernel.InitializeState();
        IrstKernel.Evaluate(spec, in c0, in cmd, target, in cloudEnv, sensorPos, LevelNorth, 2.0, 2.0,
            out IrstState cCloud, out DetectionMeasurement detCloud, out LaserEmission lrfCloud, out IrstDiagnostics diagCloud);
        Assert.True(diagCloud.FrameExecuted);
        Assert.True(diagCloud.Detected, "IRST target behind the LRF-opaque cloud deck should still be resolved in MWIR.");
        Assert.True(diagCloud.LrfFired);
        Assert.True(lrfCloud.Emitting);
        Assert.True(diagCloud.LrfFalseShortReturn);
        Assert.False(diagCloud.LrfMissedTarget);
        Assert.True(cCloud.LrfFalseShortReturn);
        Assert.True((detCloud.Mask & MeasurementMask.Range) != 0);
        Assert.Equal(entryM, detCloud.RangeM, 6);
        Assert.True(detCloud.RangeM < targetPath.RangeM - 5000.0);

        // 3) LRF pointing jitter miss: the detected track still updates its angles, but the
        //    jittered beam passes outside target radius + beam half-radius at 10 km, so the
        //    LRF reports a miss (no Range bit, zero range) rather than a range return.
        IrstSpec jitterSpec = MakeSpec(0.01);
        IrstState j0 = IrstKernel.InitializeState();
        IrstKernel.Evaluate(jitterSpec, in j0, in cmd, target, in clearEnv, sensorPos, LevelNorth, 2.0, 2.0,
            out IrstState jNext, out DetectionMeasurement detMiss, out LaserEmission lrfMiss, out IrstDiagnostics diagMiss);
        Assert.True(diagMiss.FrameExecuted);
        Assert.True(diagMiss.Detected);
        Assert.True(diagMiss.LrfFired);
        Assert.True(lrfMiss.Emitting);
        Assert.True(diagMiss.LrfMissedTarget);
        Assert.False(diagMiss.LrfFalseShortReturn);
        Assert.False(jNext.LrfFalseShortReturn);
        Assert.True((detMiss.Mask & MeasurementMask.Range) == 0);
        Assert.Equal(0.0, detMiss.RangeM);
        Assert.True((detMiss.Mask & MeasurementMask.Azimuth) != 0);
        double jitterAngle = Math.Acos(Math.Clamp(DotProduct(lrfMiss.DirectionWorld, new Vec3d(0.0, 1.0, 0.0)), -1.0, 1.0));
        double missAtTarget = 10000.0 * Math.Sin(Math.Min(Math.PI * 0.5, jitterAngle));
        double clearRadius = 1.0 + (10000.0 * jitterSpec.LrfDivergenceRad * 0.5);
        Assert.True(missAtTarget > clearRadius * 5.0, $"Jittered miss distance {missAtTarget:F2} m should clearly exceed target+beam radius {clearRadius:F2} m (jitter angle {jitterAngle:E3} rad).");
        Assert.True(jitterAngle > 1e-3 && jitterAngle < 0.1);
        Console.WriteLine($"PHASE4D1_GATES LRF_CLOUD clearRange={detClear.RangeM:F1}m cloudEntry={entryM:F1}m cloudFalseShortRange={detCloud.RangeM:F1}m cloudPathDepth={targetPath.CloudOpticalDepth:F1} jitterMiss={missAtTarget:F2}m>radius{clearRadius:F1}m");
    }

    [Fact]
    public void IrstSearchVsSttCadenceAndPassiveIrstLrfPlatformKeepsRfBusSilentAndRwrQuiet()
    {
        // 1) Kernel cadence: Search executes on SearchFramePeriodS (2.0 s); STT executes on
        //    1/SttRateHz (20 Hz -> 0.05 s). FrameExecuted / FrameCounter must track both.
        var spec = new IrstSpec { SearchFramePeriodS = 2.0, SttRateHz = 20.0, SearchAngleNoiseRad = 0.0, SttAngleNoiseRad = 0.0 };
        OpticalEnvironment env = ClearSkyEnv();
        Vec3d sensorPos = new(0.0, 0.0, 5000.0);
        const int Ticks = 400;
        const double Dt = 0.01;
        var searchCmd = new IrstCommand { Mode = IrstMode.Search };
        var sttCmd = new IrstCommand { Mode = IrstMode.Stt, CueDirectionWorld = new Vec3d(0.0, 1.0, 0.0) };
        IrstState searchState = IrstKernel.InitializeState();
        IrstState sttState = IrstKernel.InitializeState();
        var searchExecTicks = new List<int>();
        var sttExecTicks = new List<int>();
        for (int tick = 1; tick <= Ticks; tick++)
        {
            double t = tick * Dt;
            IrstKernel.Evaluate(spec, in searchState, in searchCmd, ReadOnlySpan<RadiantPrimitive>.Empty, in env, sensorPos, LevelNorth, t, Dt,
                out searchState, out _, out _, out IrstDiagnostics searchDiag);
            IrstKernel.Evaluate(spec, in sttState, in sttCmd, ReadOnlySpan<RadiantPrimitive>.Empty, in env, sensorPos, LevelNorth, t, Dt,
                out sttState, out _, out _, out IrstDiagnostics sttDiag);
            if (searchDiag.FrameExecuted)
            {
                searchExecTicks.Add(tick);
            }

            if (sttDiag.FrameExecuted)
            {
                sttExecTicks.Add(tick);
            }
        }

        Assert.Equal(2, searchExecTicks.Count);
        Assert.Equal(200, searchExecTicks[0]);
        Assert.Equal(400, searchExecTicks[1]);
        Assert.Equal(Ticks / 5, sttExecTicks.Count);
        Assert.Equal(5, sttExecTicks[0]);
        Assert.Equal(400, sttExecTicks[^1]);
        for (int i = 0; i < sttExecTicks.Count; i++)
        {
            Assert.Equal((i + 1) * 5, sttExecTicks[i]);
        }

        Assert.Equal(2u, searchState.FrameCounter);
        Assert.Equal(80u, sttState.FrameCounter);
        Assert.Equal(0.0, searchState.FrameAccumulatorS, 9);
        Assert.Equal(0.0, sttState.FrameAccumulatorS, 9);
        // Search must revisit 40x slower than a 20 Hz STT frame.
        Assert.Equal(40, sttExecTicks.Count / searchExecTicks.Count);

        // 2) World: a passive IRST+LRF platform firing its laser at a target airframe that
        //    carries an X-band RWR. IRST is passive and the LRF is an optical laser, so the
        //    RF bus stays empty on every tick and the enemy RWR never emits RwrDetected.
        SimDefSet assets = BuildAssets(
            ("airframe.simdef", RichAirframeYaml("maws_uvc.simdef")),
            ("enemy.simdef", BaseAirframeYaml() + "\n" + """
                sensor_mounts:
                  - kind: rwr
                    asset: rwr.simdef
                    offset_body_m: [0.0, 0.0, 0.0]
                """),
            ("irst.simdef", """
                role: irst
                has_lrf: true
                lrf_band: laser_1540
                search_frame_period_s: 2.0
                stt_rate_hz: 20.0
                lrf_cooldown_s: 0.25
                """),
            ("maws_uvc.simdef", MawsUvcYaml(framePeriodS: 0.2)),
            ("lwr.simdef", """
                role: lwr
                quadrant_count: 4
                sensitivity_threshold_wm2: 1e-9
                """),
            ("dircm.simdef", DircmYaml(fineCamera: false)),
            ("rwr.simdef", RwrYaml));
        Assert.Equal(SensorMountKind.Rwr, assets.Airframes["enemy.simdef"].SensorMounts[0].Kind);
        SimWorld world = SimWorld.CreateMultiBody(Dt, 77UL, 16, 64, assets.ConfigSetHash);
        var ownInit = new FlightState(new Vec3d(0.0, 0.0, 5000.0), new Vec3d(0.0, 180.0, 0.0), LevelNorth, default);
        EntityHandle own = world.SpawnAirframe(assets, "airframe.simdef", "air.simdef", null, in ownInit, faction: 1);
        var enemyInit = new FlightState(new Vec3d(1500.0, 3000.0, 5000.0), new Vec3d(0.0, -180.0, 0.0), FrameRotation.BodyToWorld(Math.PI, 0.0, 0.0), default);
        EntityHandle enemy = world.SpawnAirframe(assets, "enemy.simdef", "air.simdef", null, in enemyInit, faction: 2);
        world.SetAirframeInput(own, new PlayerInput { ThrottleLin = 0.8 });
        world.SetAirframeInput(enemy, new PlayerInput { ThrottleLin = 0.6 });
        world.SetIrstCommand(own, new IrstCommand { Mode = IrstMode.Stt, CueDirectionWorld = new Vec3d(0.0, 1.0, 0.0), FireLrf = true });
        PlayerInput input = new() { ThrottleLin = 0.8 };
        Span<CausalEvent> events = stackalloc CausalEvent[128];
        int rwrDetected = 0;
        int totalEvents = 0;
        int rfEmittingTicks = 0;
        int firstLaserTick = -1;
        int laserTicks = 0;
        int irstFrames = 0;
        for (int tick = 1; tick <= 120; tick++)
        {
            SimWorld.AdvanceSteps(ref world, in input, 1, Dt);
            if (world.GetRfBusEmissionsForTest().Length != 0)
            {
                rfEmittingTicks++;
            }

            if (world.LaserBusCount > 0)
            {
                laserTicks++;
                if (firstLaserTick < 0)
                {
                    firstLaserTick = tick;
                }
            }

            if (world.TryGetIrstState(own, out _, out IrstDiagnostics irstDiag) && irstDiag.FrameExecuted)
            {
                irstFrames++;
            }

            int drained = world.Events.Drain(events);
            totalEvents += drained;
            for (int e = 0; e < drained; e++)
            {
                if (events[e].Code == EventCode.RwrDetected)
                {
                    rwrDetected++;
                }
            }
        }

        Assert.True(irstFrames >= 20, $"Expected STT IRST frames at 20 Hz over 1.2 s, got {irstFrames}.");
        Assert.True(laserTicks >= 3, $"Expected the IRST LRF to fire on cooldown cadence while passive, got {laserTicks} laser ticks (first {firstLaserTick}).");
        Assert.Equal(5, firstLaserTick);
        Assert.Equal(0, rfEmittingTicks);
        Assert.Equal(0, rwrDetected);
        Assert.True(world.TryGetAirframeState(enemy, out _, out _));
        Console.WriteLine($"PHASE4D1_GATES IRST_CADENCE searchFrames=2@[200,400] sttFrames=80@every5 firstSttTick=5; PASSIVE_RF rfEmittingTicks=0 rwrDetectedEvents=0 totalEvents={totalEvents} laserTicks={laserTicks} firstLaserTick={firstLaserTick} irstFrames={irstFrames}");
    }

    [Fact]
    public void OrdnanceDynamicsBearingOnlyFallbackSteersFromChannelLosRateAndCoastsWithZeroNominalClosure()
    {
        const double NominalClosing = 500.0;
        SimDefSet fastAssets = BuildAssets(("aam.simdef", DigitalHybridMissileYaml(nominalClosingSpeedMps: NominalClosing)));
        SimDefSet zeroAssets = BuildAssets(("aam.simdef", DigitalHybridMissileYaml()));
        OrdnanceDefinition fastDef = fastAssets.Ordnances["aam.simdef"];
        OrdnanceDefinition zeroDef = zeroAssets.Ordnances["aam.simdef"];
        Assert.Equal(NominalClosing, fastDef.Guidance!.NominalClosingSpeedMps);
        Assert.Equal(0.0, zeroDef.Guidance!.NominalClosingSpeedMps);
        Assert.Equal(OrdnanceGuidanceLaw.PnApn, fastDef.Guidance.GuidanceLaw);
        Assert.Equal(GuidanceComputerKind.DigitalHybridGnc, fastDef.Guidance.GuidanceComputerKind);
        var fastSetup = new OrdnanceSetup(fastDef, fastAssets.Atmospheres["air.simdef"], "aam.simdef", "air.simdef");
        var zeroSetup = new OrdnanceSetup(zeroDef, zeroAssets.Atmospheres["air.simdef"], "aam.simdef", "air.simdef");
        NavSensorMask installed = fastDef.Guidance.InstalledNavSensors;
        var st = new OrdnanceState(new Vec3d(0.0, 0.0, 5000.0), new Vec3d(0.0, 250.0, 0.0), LevelNorth, default, 0.0);
        var invalidTrack = default(OrdnanceTrackEstimate);
        Assert.False(invalidTrack.Valid);
        var baseGuidance = new OrdnanceGuidanceState(
            FinPitchRad: 0.0, FinYawRad: 0.0, TvcPitchRad: 0.0, TvcYawRad: 0.0,
            GuidanceElapsedS: 0.015, CmdRatePitchRadps: 0.0, CmdRateYawRadps: 0.0,
            GuidanceInitialized: true, HobsLatched: true, ActiveNavSensors: installed);

        GuidanceChannelSample BearingOnlySecondary(Vec3d losRateWorld) => new()
        {
            Valid = true,
            HasRange = false,
            LosDirWorld = new Vec3d(0.0, 1.0, 0.0),
            LosRateRadps = 0.02,
            LosRateRadpsWorld = losRateWorld,
            AngleVarRad2 = 1e-5,
            TimestampS = 10.0,
        };

        // 1) Primary track invalid; only the surviving bearing-only channel [1] is valid and
        //    carries a world LOS-rate vector non-parallel to the LOS. Fusion stays range-free
        //    and StepGuided must steer from cross(omega_LOS, LOS) using the configured
        //    nominal closing speed instead of throwing or falling back to zero.
        GuidanceChannelBank bank = default;
        bank[(int)GuidanceChannelSlot.SecondarySeeker] = BearingOnlySecondary(new Vec3d(0.02, 0.0, 0.0));
        HybridGncEstimate est = HybridGncKernel.FuseChannels(in bank);
        Assert.True(est.Valid);
        Assert.False(est.HasValidRangePrior);
        Assert.Equal(0, est.FusedChannelCount);
        Assert.Equal((int)GuidanceChannelSlot.SecondarySeeker, est.ActiveSourceSlot);
        Assert.Equal(0.02, est.LosRateRadpsWorld.X, 12);
        Assert.Equal(0.0, est.LosRateRadpsWorld.Y);
        Assert.Equal(0.0, est.LosRateRadpsWorld.Z);
        Assert.Equal(0.02, bank[1].LosRateRadpsWorld.X, 12);
        Assert.Equal(0.02, est.LosRateRadps, 12);

        OrdnanceNavState nav = OrdnanceNavState.CreateDefault(installed);
        nav.JammedMask = NavSensorMask.None;
        OrdnanceGuidanceState gs = baseGuidance;
        OrdnanceState next = OrdnanceDynamics.StepGuided(fastSetup, in st, in gs, in invalidTrack, 10.01, 0.01, ref nav, ref bank, out gs);
        Assert.False(bank[0].Valid);
        Assert.True(bank[1].Valid);
        Assert.True(gs.GuidanceInitialized);
        double pitchPos = gs.CmdRatePitchRadps;
        double yawPos = gs.CmdRateYawRadps;
        Assert.True(double.IsFinite(pitchPos) && double.IsFinite(yawPos));
        Assert.True(pitchPos > 0.5, $"Expected a positive pitch command from the upward PN acceleration (omega_LOS x LOS = +Z world), got pitch={pitchPos:E4}, yaw={yawPos:E4}.");
        Assert.InRange(Math.Abs(yawPos), 0.0, 0.5);
        double cmdPos = Math.Abs(pitchPos) + Math.Abs(yawPos);
        Assert.InRange(cmdPos, 1.0, 8.0);
        Assert.Equal(0.0, gs.GuidanceElapsedS, 9); // 80 Hz terminal update consumed the 0.025 s clock
        AssertFiniteOrdnanceState(next);
        Assert.True(next.FlightTimeS > 0.009);

        // Counterfactual: the same surviving channel with the OPPOSITE world LOS-rate vector
        // must flip the steering command: the command really comes from the channel vector.
        GuidanceChannelBank flippedBank = default;
        flippedBank[(int)GuidanceChannelSlot.SecondarySeeker] = BearingOnlySecondary(new Vec3d(-0.02, 0.0, 0.0));
        HybridGncEstimate flippedEst = HybridGncKernel.FuseChannels(in flippedBank);
        Assert.Equal(-0.02, flippedEst.LosRateRadpsWorld.X, 12);
        OrdnanceNavState navFlip = OrdnanceNavState.CreateDefault(installed);
        navFlip.JammedMask = NavSensorMask.None;
        OrdnanceGuidanceState gsFlip = baseGuidance;
        OrdnanceState nextFlip = OrdnanceDynamics.StepGuided(fastSetup, in st, in gsFlip, in invalidTrack, 10.01, 0.01, ref navFlip, ref flippedBank, out gsFlip);
        Assert.True(gsFlip.CmdRatePitchRadps < -0.5, $"Reversing the LOS-rate vector must reverse the pitch command, got {gsFlip.CmdRatePitchRadps:E4}.");
        Assert.Equal(-pitchPos, gsFlip.CmdRatePitchRadps, 9);
        // The pitch command is driven purely by the (world vertical) PN acceleration and
        // flips exactly. The small yaw trim is aerodynamic (lateral wind/turn-rate trim) and
        // is independent of the LOS-rate vector's sign, so it must stay unchanged.
        Assert.Equal(yawPos, gsFlip.CmdRateYawRadps, 9);
        AssertFiniteOrdnanceState(nextFlip);

        // 2) PnApn with NominalClosingSpeedMps == 0 and an invalid primary track: the same
        //    bearing-only fallback has no positive PN gain, so it must coast with zero
        //    command (no InvalidOperationException) and produce a finite state.
        GuidanceChannelBank zeroBank = default;
        zeroBank[(int)GuidanceChannelSlot.SecondarySeeker] = BearingOnlySecondary(new Vec3d(0.02, 0.0, 0.0));
        HybridGncEstimate zeroEst = HybridGncKernel.FuseChannels(in zeroBank);
        Assert.True(zeroEst.Valid);
        Assert.False(zeroEst.HasValidRangePrior);
        Assert.Equal((int)GuidanceChannelSlot.SecondarySeeker, zeroEst.ActiveSourceSlot);
        OrdnanceNavState navZero = OrdnanceNavState.CreateDefault(zeroDef.Guidance.InstalledNavSensors);
        navZero.JammedMask = NavSensorMask.None;
        OrdnanceGuidanceState gsZero = baseGuidance with { ActiveNavSensors = zeroDef.Guidance.InstalledNavSensors };
        OrdnanceState nextZero = OrdnanceDynamics.StepGuided(zeroSetup, in st, in gsZero, in invalidTrack, 10.01, 0.01, ref navZero, ref zeroBank, out gsZero);
        Assert.False(zeroBank[0].Valid);
        Assert.True(zeroBank[1].Valid);
        Assert.Equal(0.0, gsZero.CmdRatePitchRadps);
        Assert.Equal(0.0, gsZero.CmdRateYawRadps);
        Assert.Equal(0.0, gsZero.GuidanceElapsedS, 9);
        AssertFiniteOrdnanceState(nextZero);
        Assert.True(double.IsFinite(navZero.FreeRunningTimeS));
        Console.WriteLine($"PHASE4D1_GATES HYBRID_BEARING_FALLBACK nominal500 pitch={pitchPos:F5} yaw={yawPos:F5} flippedPitch={gsFlip.CmdRatePitchRadps:F5} nominal0 pitch={gsZero.CmdRatePitchRadps:F5} yaw={gsZero.CmdRateYawRadps:F5} finite=true");
    }

    [Fact]
    public void PitchedBankedBodyWithRotatedMountsFollowsSensorFrdConventionAcrossIrstMawsLwr()
    {
        // Non-trivial platform attitude (yaw 0.4 rad, pitch +0.25 rad nose-up, roll +0.35 rad
        // right-wing-down) and a non-identity sensor mount rotation. SimWorld computes the
        // sensor attitude as sensorToWorld = platformBodyToWorld * mountToBody; the kernels
        // must interpret world emitters in that sensor FRD frame, not the platform frame.
        Quatd platformToWorld = FrameRotation.BodyToWorld(0.4, 0.25, 0.35);
        const double mountYaw = -0.7, mountPitch = 0.12, mountRoll = -0.2;
        Quatd sensorToWorld = ComposeMountToWorld(platformToWorld, mountYaw, mountPitch, mountRoll);
        double mountMismatchRad = AngleBetween(
            FrameRotation.Rotate(sensorToWorld, new Vec3d(1.0, 0.0, 0.0)),
            FrameRotation.Rotate(platformToWorld, new Vec3d(1.0, 0.0, 0.0)));
        Assert.True(mountMismatchRad > 0.5, $"Rotated mount must change the sensor boresight; mismatch {mountMismatchRad} rad.");
        OpticalEnvironment env = ClearSkyEnv();
        Vec3d sensorPos = new(123.0, -456.0, 5000.0);
        const double az = 0.5, el = 0.2, rangeM = 3000.0;
        Vec3d inForWorld = AddVec(sensorPos, RotateSensorDir(sensorToWorld, az, el, rangeM));
        Vec3d belowMirrorWorld = AddVec(sensorPos, RotateSensorDir(sensorToWorld, az, -el, rangeM));
        Vec3d leftMirrorWorld = AddVec(sensorPos, RotateSensorDir(sensorToWorld, -az, el, rangeM));

        // ---- IRST: sensor-frame FOR window az +0.35..+0.65 rad (right), el +0.10..+0.30 rad (up).
        var irstSpec = new IrstSpec
        {
            AzimuthMinRad = 0.35,
            AzimuthMaxRad = 0.65,
            ElevationMinRad = 0.10,
            ElevationMaxRad = 0.30,
            SearchFramePeriodS = 2.0,
            SearchAngleNoiseRad = 0.0,
            SttAngleNoiseRad = 0.0,
            SensitivityThresholdWm2 = 1e-12,
        };
        var irstCmd = new IrstCommand { Mode = IrstMode.Search };
        RadiantPrimitive[] irstIn = { MakePrimitive(inForWorld, SpectralBand.MwirCont, 500.0) };
        IrstState is0 = IrstKernel.InitializeState();
        IrstKernel.Evaluate(irstSpec, in is0, in irstCmd, irstIn, in env, sensorPos, sensorToWorld, 2.0, 2.0,
            out _, out DetectionMeasurement detIn, out _, out IrstDiagnostics diagIrstIn);
        Assert.True(diagIrstIn.Detected);
        Assert.Equal(0, diagIrstIn.RejectedFor);
        Assert.Equal(az, detIn.AzRad, 9);
        Assert.Equal(el, detIn.ElRad, 9);
        RadiantPrimitive[] irstBelow = { MakePrimitive(belowMirrorWorld, SpectralBand.MwirCont, 500.0) };
        IrstKernel.Evaluate(irstSpec, in is0, in irstCmd, irstBelow, in env, sensorPos, sensorToWorld, 2.0, 2.0,
            out _, out DetectionMeasurement detBelow, out _, out IrstDiagnostics diagIrstBelow);
        Assert.False(diagIrstBelow.Detected);
        Assert.Equal(1, diagIrstBelow.RejectedFor);
        Assert.Equal(MeasurementMask.None, detBelow.Mask);
        RadiantPrimitive[] irstLeft = { MakePrimitive(leftMirrorWorld, SpectralBand.MwirCont, 500.0) };
        IrstKernel.Evaluate(irstSpec, in is0, in irstCmd, irstLeft, in env, sensorPos, sensorToWorld, 2.0, 2.0,
            out _, out _, out _, out IrstDiagnostics diagIrstLeft);
        Assert.False(diagIrstLeft.Detected);
        Assert.Equal(1, diagIrstLeft.RejectedFor);

        // ---- MAWS: same sensor-frame window; UVC burn-through confirms only the +az/+el emitter.
        var mawsSpec = new MawsSpec
        {
            Kind = MawsKind.UvcSolarBlind,
            AzimuthMinRad = 0.35,
            AzimuthMaxRad = 0.65,
            ElevationMinRad = 0.10,
            ElevationMaxRad = 0.30,
            FramePeriodS = 0.2,
            DropTimeoutS = 0.3,
            DetectionThresholdWm2 = 1e-10,
        };
        MawsState ms0 = MawsKernel.InitializeState();
        RadiantPrimitive[] mawsIn = { MakePrimitive(inForWorld, SpectralBand.Uvc, 20.0) };
        MawsKernel.Evaluate(mawsSpec, in ms0, mawsIn, in env, sensorPos, sensorToWorld, 0.2, 0.2, out MawsState msIn, out MawsDiagnostics diagMawsIn);
        Assert.Equal(0, diagMawsIn.RejectedFor);
        Assert.Equal(1, diagMawsIn.ConfirmedCount);
        Vec3d expectedUnitLos = new((inForWorld.X - sensorPos.X) / rangeM, (inForWorld.Y - sensorPos.Y) / rangeM, (inForWorld.Z - sensorPos.Z) / rangeM);
        Assert.True(DotProduct(msIn.Slots[0].LosDirWorld, expectedUnitLos) > 1.0 - 1e-9);
        RadiantPrimitive[] mawsBelow = { MakePrimitive(belowMirrorWorld, SpectralBand.Uvc, 20.0) };
        MawsKernel.Evaluate(mawsSpec, in ms0, mawsBelow, in env, sensorPos, sensorToWorld, 0.2, 0.2, out _, out MawsDiagnostics diagMawsBelow);
        Assert.Equal(1, diagMawsBelow.RejectedFor);
        Assert.Equal(0, diagMawsBelow.ConfirmedCount);
        RadiantPrimitive[] mawsLeft = { MakePrimitive(leftMirrorWorld, SpectralBand.Uvc, 20.0) };
        MawsKernel.Evaluate(mawsSpec, in ms0, mawsLeft, in env, sensorPos, sensorToWorld, 0.2, 0.2, out _, out MawsDiagnostics diagMawsLeft);
        Assert.Equal(1, diagMawsLeft.RejectedFor);
        Assert.Equal(0, diagMawsLeft.ConfirmedCount);

        // ---- LWR: azimuth quadrant and quantized AoAWorld follow the rotated sensor frame.
        var lwrSpec = new LwrSpec { QuadrantCount = 4, ElevationHalfAngleRad = Math.PI / 3.0, SensitivityThresholdWm2 = 1e-9 };
        const double beaconRangeM = 1000.0;
        LwrState l0 = LwrKernel.InitializeState();

        // Right, slightly above the sensor horizon: body az = +1.9 rad -> quadrant 1 (centre +pi/2 = body +Y).
        const double rightAz = 1.9, rightEl = 0.4;
        Vec3d rightSource = AddVec(sensorPos, RotateSensorDir(sensorToWorld, rightAz, rightEl, beaconRangeM));
        LaserEmission rightBeam = MakeLaserToward(sensorPos, rightSource, SpectralBand.Laser1064, 1000.0, 0.002, 15.0);
        LwrKernel.Evaluate(lwrSpec, in l0, new[] { rightBeam }, in env, sensorPos, sensorToWorld, 1.0, out LwrState lRight, out LwrDiagnostics lRightDiag);
        Assert.Equal(1, lRightDiag.AcceptedDirect);
        Assert.Equal(0, lRightDiag.RejectedFor);
        Assert.Equal(1, lRight.ActiveCount);
        LwrWarning rightWarning = lRight.Warnings[0];
        Assert.Equal(SpectralBand.Laser1064, rightWarning.Band);
        Assert.Equal(LwrSignalClass.Designator, rightWarning.SignalClass);
        int expectedRightQuadrant = ExpectedLwrQuadrant(rightAz, 4);
        Assert.Equal(1, expectedRightQuadrant);
        Assert.Equal(expectedRightQuadrant, rightWarning.QuadrantIndex);
        Vec3d expectedRightAoa = FrameRotation.Rotate(sensorToWorld, new Vec3d(Math.Cos(ExpectedLwrQuadrantCenterAz(1, 4)), Math.Sin(ExpectedLwrQuadrantCenterAz(1, 4)), 0.0));
        AssertVecNear(expectedRightAoa, rightWarning.AoAWorld);
        Assert.True(DotProduct(rightWarning.AoAWorld, FrameRotation.Rotate(sensorToWorld, new Vec3d(0.0, 1.0, 0.0))) > 1.0 - 1e-12);
        // Quantized AoA is the rotated sensor-horizontal quadrant centre, not the raw line of sight
        // and not the platform-only frame.
        double aoaToRawLos = AngleBetween(rightWarning.AoAWorld, new Vec3d((rightSource.X - sensorPos.X) / beaconRangeM, (rightSource.Y - sensorPos.Y) / beaconRangeM, (rightSource.Z - sensorPos.Z) / beaconRangeM));
        Assert.True(aoaToRawLos > 0.5, $"Quantized AoA should sit at the quadrant centre, {aoaToRawLos:F3} rad away from the raw LOS.");
        Vec3d platformOnlyAoa = FrameRotation.Rotate(platformToWorld, new Vec3d(0.0, 1.0, 0.0));
        double mountAoaDelta = AngleBetween(platformOnlyAoa, rightWarning.AoAWorld);
        Assert.True(mountAoaDelta > 0.5, $"Mount rotation must move AoAWorld away from the platform-only frame by {mountAoaDelta:F3} rad.");

        // Left, slightly above the horizon: body az = -1.9 rad -> quadrant 3 (centre -pi/2 = body -Y).
        const double leftAz = -1.9;
        Vec3d leftSource = AddVec(sensorPos, RotateSensorDir(sensorToWorld, leftAz, rightEl, beaconRangeM));
        LaserEmission leftBeam = MakeLaserToward(sensorPos, leftSource, SpectralBand.Laser1064, 1000.0, 0.002, 15.0);
        LwrKernel.Evaluate(lwrSpec, in l0, new[] { leftBeam }, in env, sensorPos, sensorToWorld, 1.0, out LwrState lLeft, out LwrDiagnostics lLeftDiag);
        Assert.Equal(1, lLeftDiag.AcceptedDirect);
        Assert.Equal(1, lLeft.ActiveCount);
        Assert.Equal(3, ExpectedLwrQuadrant(leftAz, 4));
        Assert.Equal(3, lLeft.Warnings[0].QuadrantIndex);
        Vec3d expectedLeftAoa = FrameRotation.Rotate(sensorToWorld, new Vec3d(0.0, -1.0, 0.0));
        AssertVecNear(expectedLeftAoa, lLeft.Warnings[0].AoAWorld);

        // Elevation magnitude gate in the rotated frame: +0.6 rad is inside +-pi/3, +1.25 rad is not.
        Vec3d insideUpSource = AddVec(sensorPos, RotateSensorDir(sensorToWorld, 0.7, 0.6, beaconRangeM));
        LaserEmission insideUpBeam = MakeLaserToward(sensorPos, insideUpSource, SpectralBand.Laser1064, 1000.0, 0.002, 15.0);
        LwrKernel.Evaluate(lwrSpec, in l0, new[] { insideUpBeam }, in env, sensorPos, sensorToWorld, 1.0, out LwrState lInsideUp, out LwrDiagnostics lInsideUpDiag);
        Assert.Equal(0, lInsideUpDiag.RejectedFor);
        Assert.Equal(1, lInsideUp.ActiveCount);
        Vec3d tooHighSource = AddVec(sensorPos, RotateSensorDir(sensorToWorld, rightAz, 1.25, beaconRangeM));
        LaserEmission tooHighBeam = MakeLaserToward(sensorPos, tooHighSource, SpectralBand.Laser1064, 1000.0, 0.002, 15.0);
        LwrKernel.Evaluate(lwrSpec, in l0, new[] { tooHighBeam }, in env, sensorPos, sensorToWorld, 1.0, out LwrState lTooHigh, out LwrDiagnostics lTooHighDiag);
        Assert.Equal(1, lTooHighDiag.RejectedFor);
        Assert.Equal(0, lTooHigh.ActiveCount);
        Console.WriteLine($"PHASE4D1_GATES FRD_PITCHED_BANKED mountMismatch={mountMismatchRad:F4}rad irstAz={detIn.AzRad:F4} irstEl={detIn.ElRad:F4} irstMirrorRejected={diagIrstBelow.RejectedFor}/{diagIrstLeft.RejectedFor} mawsConfirmed=1 mawsMirrorRejected={diagMawsBelow.RejectedFor}/{diagMawsLeft.RejectedFor} lwrQuadrants=1/3 lwrAoaToRawLos={aoaToRawLos:F4}rad mountAoaDelta={mountAoaDelta:F4}rad lwrElevationRejected={lTooHighDiag.RejectedFor}");
    }

    [Fact]
    public void LwrQuadrantAoAWorldBandDirectMainlobeOcclusionAndPrfClassification()
    {
        var spec = new LwrSpec { QuadrantCount = 6, ElevationHalfAngleRad = Math.PI / 3.0, SensitivityThresholdWm2 = 1e-9 };
        Assert.Equal(SpectralBandMask.Laser1064 | SpectralBandMask.Laser1540, spec.SpectralBandMask);
        OpticalEnvironment env = ClearSkyEnv(visibilityKm: 23.0);
        Vec3d rx = new(0.0, 0.0, 5000.0);
        const double rangeM = 1000.0;
        Vec3d src1064 = AddVec(rx, RotateSensorDir(LevelNorth, 0.6, 0.1, rangeM));
        Vec3d src1540 = AddVec(rx, RotateSensorDir(LevelNorth, -0.9, 0.05, rangeM));
        Vec3d srcMwir = AddVec(rx, RotateSensorDir(LevelNorth, 0.1, 0.0, rangeM));
        LaserEmission beam1064 = MakeLaserToward(rx, src1064, SpectralBand.Laser1064, 1000.0, 0.002, 15.0);
        LaserEmission beam1540 = MakeLaserToward(rx, src1540, SpectralBand.Laser1540, 2000.0, 0.002, 0.0);
        LaserEmission beamMwir = MakeLaserToward(rx, srcMwir, SpectralBand.MwirCont, 100000.0, 0.002, 1000.0);
        LwrState s0 = LwrKernel.InitializeState();
        LwrKernel.Evaluate(spec, in s0, new[] { beam1064, beam1540, beamMwir }, in env, rx, LevelNorth, 1.0, out LwrState state, out LwrDiagnostics diag);
        Assert.Equal(3, diag.EvaluatedBeams);
        Assert.Equal(1, diag.RejectedPassband); // MWIR is not a laser line: outside the LWR passband
        Assert.Equal(2, diag.AcceptedDirect);
        Assert.Equal(0, diag.AcceptedScatter);
        Assert.Equal(0, diag.RejectedFor);
        Assert.Equal(0, diag.RejectedOccluded);
        Assert.Equal(2, state.ActiveCount);

        // In-band 1064 nm designator (PRF 15 Hz): quadrant 1 of 6 has its centre at az = +60 deg.
        LwrWarning w1064 = state.Warnings[0];
        Assert.True(w1064.Valid);
        Assert.Equal(SpectralBand.Laser1064, w1064.Band);
        Assert.Equal(15.0, w1064.PrfHz);
        Assert.Equal(LwrSignalClass.Designator, w1064.SignalClass);
        Assert.Equal(0, w1064.IsNearMissScatter ? 1 : 0);
        Assert.Equal(1, ExpectedLwrQuadrant(0.6, 6));
        Assert.Equal(1, w1064.QuadrantIndex);
        double center1064Az = ExpectedLwrQuadrantCenterAz(1, 6);
        Assert.Equal(Math.PI / 3.0, center1064Az, 12);
        Vec3d expectedAoa1064 = FrameRotation.Rotate(LevelNorth, new Vec3d(Math.Cos(center1064Az), Math.Sin(center1064Az), 0.0));
        AssertVecNear(expectedAoa1064, w1064.AoAWorld);
        Vec3d rawLos1064 = new((src1064.X - rx.X) / rangeM, (src1064.Y - rx.Y) / rangeM, (src1064.Z - rx.Z) / rangeM);
        double aoaOffset1064 = AngleBetween(w1064.AoAWorld, rawLos1064);
        // Quantized to the +60 deg centre (raw source az 34.4 deg, el +0.1 rad): the 3-D angle
        // mixes the 0.447 rad azimuth offset with the 0.1 rad elevation dropped by quantization.
        double expectedAoaOffset1064 = AngleBetween(expectedAoa1064, RotateSensorDir(LevelNorth, 0.6, 0.1, 1.0));
        Assert.InRange(aoaOffset1064, 0.45, 0.46);
        Assert.Equal(expectedAoaOffset1064, aoaOffset1064, 9);
        // Direct mainlobe irradiance matches the Gaussian beam budget with the optical-path transmittance.
        OpticalPathResult directPath = OpticalPathIntegrator.Evaluate(in env, new OpticalPathRequest { FromM = src1064, ToM = rx, Bands = SpectralBands.ToMask(SpectralBand.Laser1064) });
        double tau1064 = directPath.GetTransmittanceLin(SpectralBand.Laser1064);
        double spotRadius = Math.Max(0.05, rangeM * beam1064.DivergenceRad * 0.5);
        double expectedDirect1064 = (beam1064.PeakPowerW / (Math.PI * spotRadius * spotRadius)) * tau1064;
        Assert.InRange(w1064.IrradianceWm2 / expectedDirect1064, 0.999, 1.001);

        // In-band 1540 nm single-shot rangefinder (PRF 0 Hz): quadrant 5 centre az = -60 deg.
        LwrWarning w1540 = state.Warnings[1];
        Assert.True(w1540.Valid);
        Assert.Equal(SpectralBand.Laser1540, w1540.Band);
        Assert.Equal(0.0, w1540.PrfHz);
        Assert.Equal(LwrSignalClass.Rangefinder, w1540.SignalClass);
        Assert.Equal(5, ExpectedLwrQuadrant(-0.9, 6));
        Assert.Equal(5, w1540.QuadrantIndex);
        double center1540Az = ExpectedLwrQuadrantCenterAz(5, 6);
        Assert.Equal(-Math.PI / 3.0, center1540Az, 12);
        Vec3d expectedAoa1540 = FrameRotation.Rotate(LevelNorth, new Vec3d(Math.Cos(center1540Az), Math.Sin(center1540Az), 0.0));
        AssertVecNear(expectedAoa1540, w1540.AoAWorld);
        Assert.True(DotProduct(w1540.AoAWorld, w1064.AoAWorld) < -0.4, "Left (-60 deg) and right (+60 deg) quantized AoAs must lie on opposite sides.");

        // Direct mainlobe path blocked by an opaque terrain wall between emitter and receiver:
        // the warning is rejected through the direct-occlusion branch (RejectedOccluded), not
        // downgraded to scatter and not accepted.
        var wall = new BlockingTerrain(500.0);
        OpticalEnvironment wallEnv = ClearSkyEnv(terrain: wall);
        Vec3d srcEast = new(1000.0, 0.0, 5000.0);
        LaserEmission directBlocked = MakeLaserToward(rx, srcEast, SpectralBand.Laser1064, 1000.0, 0.002, 15.0);
        OpticalPathResult blockedPath = OpticalPathIntegrator.Evaluate(in wallEnv, new OpticalPathRequest { FromM = srcEast, ToM = rx, Bands = SpectralBands.ToMask(SpectralBand.Laser1064) });
        Assert.True(blockedPath.Occluded);
        Assert.True(blockedPath.OccludedByTerrain);
        LwrState sWall = LwrKernel.InitializeState();
        LwrKernel.Evaluate(spec, in sWall, new[] { directBlocked }, in wallEnv, rx, LevelNorth, 1.0, out LwrState wallState, out LwrDiagnostics wallDiag);
        Assert.Equal(1, wallDiag.EvaluatedBeams);
        Assert.Equal(0, wallDiag.RejectedPassband);
        Assert.Equal(0, wallDiag.RejectedFor);
        Assert.Equal(0, wallDiag.AcceptedDirect);
        Assert.Equal(0, wallDiag.AcceptedScatter);
        Assert.Equal(1, wallDiag.RejectedOccluded);
        Assert.Equal(0, wallState.ActiveCount);
        Console.WriteLine($"PHASE4D1_GATES LWR_QUADRANT band1064={w1064.Band} class1064={w1064.SignalClass} quad1064={w1064.QuadrantIndex} aoaOffsetToRaw={aoaOffset1064:F4}rad irr1064={w1064.IrradianceWm2:F3}W/m2 tau1064={tau1064:F4} band1540={w1540.Band} class1540={w1540.SignalClass} quad1540={w1540.QuadrantIndex} rejectedPassband={diag.RejectedPassband} directOccludedRejected={wallDiag.RejectedOccluded}");
    }

    [Fact]
    public void LwrAerosolScatterScalesWithBetaAerAndTransmittanceAcrossVisibilities()
    {
        // Same near-miss geometry at both visibilities: laser at (1000, 0, 5000) firing west,
        // receiver at (0, 5, 5000) so the closest point (0, 0, 5000) misses by exactly 5 m
        // (off-axis 5 mrad > mainlobe limit 1.5 mrad -> aerosol scatter tier).
        OpticalEnvironment envLowVis = ClearSkyEnv(visibilityKm: 5.0);
        OpticalEnvironment envHighVis = ClearSkyEnv(visibilityKm: 23.0);
        Vec3d rx = new(0.0, 5.0, 5000.0);
        Vec3d origin = new(1000.0, 0.0, 5000.0);
        Vec3d closestPoint = new(0.0, 0.0, 5000.0);
        LaserEmission beam = new()
        {
            Emitting = true,
            OriginM = origin,
            DirectionWorld = new Vec3d(-1.0, 0.0, 0.0),
            Band = SpectralBand.Laser1064,
            PeakPowerW = 1e6,
            DivergenceRad = 0.002,
            PrfHz = 15.0,
        };
        var spec = new LwrSpec { SensitivityThresholdWm2 = 1e-10 };
        LwrState s0 = LwrKernel.InitializeState();
        LwrKernel.Evaluate(spec, in s0, new[] { beam }, in envLowVis, rx, LevelNorth, 1.0, out LwrState lowState, out LwrDiagnostics lowDiag);
        LwrKernel.Evaluate(spec, in s0, new[] { beam }, in envHighVis, rx, LevelNorth, 1.0, out LwrState highState, out LwrDiagnostics highDiag);
        Assert.Equal(1, lowDiag.AcceptedScatter);
        Assert.Equal(0, lowDiag.AcceptedDirect);
        Assert.Equal(0, lowDiag.RejectedOccluded);
        Assert.Equal(1, highDiag.AcceptedScatter);
        Assert.Equal(0, highDiag.AcceptedDirect);
        Assert.Equal(1, lowState.ActiveCount);
        Assert.Equal(1, highState.ActiveCount);
        LwrWarning low = lowState.Warnings[0];
        LwrWarning high = highState.Warnings[0];
        Assert.True(low.Valid && low.IsNearMissScatter);
        Assert.True(high.Valid && high.IsNearMissScatter);
        Assert.Equal(SpectralBand.Laser1064, low.Band);
        Assert.Equal(SpectralBand.Laser1064, high.Band);
        Assert.True(low.IrradianceWm2 > spec.SensitivityThresholdWm2);
        Assert.True(high.IrradianceWm2 > spec.SensitivityThresholdWm2);

        // Independent evaluation of the scatter tier budget for each visibility:
        //   E = P * beta_aer(local altitude) * gain * tau(origin->scatter) * tau(scatter->rx) / (4 pi miss^2)
        double betaLow = LwrKernel.ComputeLocalAerosolExtinctionPerM(SpectralBand.Laser1064, 5000.0, in envLowVis);
        double betaHigh = LwrKernel.ComputeLocalAerosolExtinctionPerM(SpectralBand.Laser1064, 5000.0, in envHighVis);
        Assert.InRange(betaLow / betaHigh, 4.59, 4.61); // 23 km / 5 km visibility scaling
        const double missM = 5.0;
        double Budget(OpticalEnvironment env, double beta)
        {
            OpticalPathResult leg1 = OpticalPathIntegrator.Evaluate(in env, new OpticalPathRequest { FromM = origin, ToM = closestPoint, Bands = SpectralBands.ToMask(SpectralBand.Laser1064) });
            OpticalPathResult leg2 = OpticalPathIntegrator.Evaluate(in env, new OpticalPathRequest { FromM = closestPoint, ToM = rx, Bands = SpectralBands.ToMask(SpectralBand.Laser1064) });
            Assert.False(leg1.Occluded);
            Assert.False(leg2.Occluded);
            return (beam.PeakPowerW * beta * spec.AerosolScatterGain * leg1.GetTransmittanceLin(SpectralBand.Laser1064) * leg2.GetTransmittanceLin(SpectralBand.Laser1064)) / (4.0 * Math.PI * missM * missM);
        }

        double expectedLow = Budget(envLowVis, betaLow);
        double expectedHigh = Budget(envHighVis, betaHigh);
        Assert.InRange(low.IrradianceWm2 / expectedLow, 0.999, 1.001);
        Assert.InRange(high.IrradianceWm2 / expectedHigh, 0.999, 1.001);

        // Low visibility has higher aerosol extinction beta_aer AND lower clear-air transmittance.
        // The irradiance ratio must track beta_aer * tau terms exactly, not just move in the
        // right direction: ratio = (betaLow/betaHigh) * (tauLow/tauHigh).
        OpticalPathResult lowLeg1 = OpticalPathIntegrator.Evaluate(in envLowVis, new OpticalPathRequest { FromM = origin, ToM = closestPoint, Bands = SpectralBands.ToMask(SpectralBand.Laser1064) });
        OpticalPathResult lowLeg2 = OpticalPathIntegrator.Evaluate(in envLowVis, new OpticalPathRequest { FromM = closestPoint, ToM = rx, Bands = SpectralBands.ToMask(SpectralBand.Laser1064) });
        OpticalPathResult highLeg1 = OpticalPathIntegrator.Evaluate(in envHighVis, new OpticalPathRequest { FromM = origin, ToM = closestPoint, Bands = SpectralBands.ToMask(SpectralBand.Laser1064) });
        OpticalPathResult highLeg2 = OpticalPathIntegrator.Evaluate(in envHighVis, new OpticalPathRequest { FromM = closestPoint, ToM = rx, Bands = SpectralBands.ToMask(SpectralBand.Laser1064) });
        double tauLow = lowLeg1.GetTransmittanceLin(SpectralBand.Laser1064) * lowLeg2.GetTransmittanceLin(SpectralBand.Laser1064);
        double tauHigh = highLeg1.GetTransmittanceLin(SpectralBand.Laser1064) * highLeg2.GetTransmittanceLin(SpectralBand.Laser1064);
        double actualRatio = low.IrradianceWm2 / high.IrradianceWm2;
        double expectedRatio = (betaLow / betaHigh) * (tauLow / tauHigh);
        Assert.True(tauLow < tauHigh, $"Haze should reduce two-leg transmittance: low={tauLow}, high={tauHigh}.");
        Assert.True(actualRatio > 3.0, $"Low-visibility scatter ({low.IrradianceWm2:E3}) should exceed high-visibility scatter ({high.IrradianceWm2:E3}) by the aerosol extinction ratio.");
        Assert.InRange(actualRatio / expectedRatio, 0.999, 1.001);
        Assert.Equal(2, ExpectedLwrQuadrant(1.5758, 6));
        Console.WriteLine($"PHASE4D1_GATES LWR_SCATTER_BETA lowVis={low.IrradianceWm2:E4}W/m2 highVis={high.IrradianceWm2:E4}W/m2 ratio={actualRatio:F4} betaLow/betaHigh={betaLow / betaHigh:F4} tauLow/tauHigh={tauLow / tauHigh:F4} expectedRatio={expectedRatio:F4} quadLow={low.QuadrantIndex}");
    }

    [Fact]
    public void IrMawsRejectsSunlitCloudGlintWhileConfirmingRealClosingThreatInSameCloudScene()
    {
        // Sunlit cloud bank ahead of the sensor: deck spans y = 8000..12000 m, z = 4600..7000 m.
        // The sun is high and to the north-east of the deck so the cloud surface radiance
        // includes both thermal emission and Blinn-Phong solar glint in the MWIR bands.
        Vec3d sensor = new(0.0, 0.0, 5000.0);
        var sunDir = new Vec3d(0.0, 0.5, 0.8660254037844387);
        var deck = new CloudVolumeField(4);
        deck.Add(new Vec3d(-8000.0, 8000.0, 4600.0), new Vec3d(8000.0, 12000.0, 7000.0), 5.0e-3);
        OpticalEnvironment env = ClearSkyEnv(visibilityKm: 23.0, clouds: deck, sun: sunDir);
        var spec = new MawsSpec
        {
            Kind = MawsKind.IrStaring,
            FramePeriodS = 0.4,
            DropTimeoutS = 1.0,
            ConfirmHitsK = 3,
            ConfirmWindowN = 5,
            CbiiMaxLosRateRadps = 0.015,
            CbiiMinGrowthRatePerS = 0.05,
            DetectionThresholdWm2 = 3.5e-7,
        };
        var bands = SpectralBandMask.MwirCont | SpectralBandMask.MwirPlume;

        // The scene is genuinely a sunlit cloud-deck background: a point in front of the deck
        // resolves its background to the cloud and the cloud MWIR radiance is strong.
        Vec3d probePos = new(0.0, 6000.0, 5000.0);
        RadiantPrimitive probe = MakePrimitive(probePos, SpectralBand.MwirCont, 100.0);
        OpticalPathResult probePath = OpticalPathIntegrator.Evaluate(in env, new OpticalPathRequest { FromM = sensor, ToM = probePos, Bands = bands, Target = probe });
        Assert.False(probePath.Occluded);
        Assert.Equal(BackgroundKind.CloudDeck, probePath.Background);
        double cloudMwirRadiance = probePath.GetBackgroundRadianceWm2Sr(SpectralBand.MwirCont) + probePath.GetBackgroundRadianceWm2Sr(SpectralBand.MwirPlume);
        Assert.True(cloudMwirRadiance > 1.0, $"Expected a sunlit cloud-deck MWIR radiance above 1 W/m2/sr, got {cloudMwirRadiance:F3}.");

        // ---- Counterfactual: a sunlit cloud glint. A bright specular hotspot sweeps across the
        // cloud face (lateral 180 m per 0.4 s frame at ~7 km => ~0.064 rad/s angular rate) while
        // its intensity first blooms (800 -> 1400 W/sr) then fades (1000 -> 600 W/sr). It is
        // above threshold and inside the association gate on every frame, so only the CBII
        // constant-bearing + sustained-growth classifier can reject it.
        MawsState glintState = MawsKernel.InitializeState();
        double[] glintX = { -240.0, -60.0, 120.0, 300.0 };
        double[] glintI = { 800.0, 1400.0, 1000.0, 600.0 };
        var glintDiags = new List<MawsDiagnostics>();
        for (int i = 0; i < glintX.Length; i++)
        {
            Vec3d pos = new(glintX[i], 7000.0, 5000.0);
            RadiantPrimitive[] glint = { MakePrimitive(pos, SpectralBand.MwirCont, glintI[i]) };
            if (i == 1)
            {
                // Frame 2 isolates the angular-rate test: the glint is brightening strongly
                // (E_dot/E > 0) yet its bearing sweeps far too fast to be a closing threat.
                OpticalPathResult gp = OpticalPathIntegrator.Evaluate(in env, new OpticalPathRequest { FromM = sensor, ToM = pos, Bands = bands, Target = glint[0] });
                Assert.False(gp.Occluded);
                Assert.Equal(BackgroundKind.CloudDeck, gp.Background);
                double direct = (glintI[i] * gp.GetTransmittanceLin(SpectralBand.MwirCont)) / (7000.0 * 7000.0);
                Assert.True(direct * spec.LookDownClutterFactor > spec.DetectionThresholdWm2, $"Glint frame 2 must exceed the IR detection threshold before clutter, got {direct:F3e} W/m2.");
            }

            MawsKernel.Evaluate(spec, in glintState, glint, in env, sensor, LevelNorth, (i + 1) * 0.4, 0.4, out glintState, out MawsDiagnostics gd);
            glintDiags.Add(gd);
            Assert.True(gd.FrameExecuted);
            Assert.Equal(1, gd.EvaluatedPrimitives);
            Assert.Equal(0, gd.RejectedFor);
            Assert.Equal(0, gd.RejectedSun);
            Assert.Equal(0, gd.RejectedThreshold);
            Assert.Equal(0, gd.ConfirmedCount);
            if (i == 0)
            {
                Assert.Equal(0, gd.RejectedCbii); // first sighting creates an unconfirmed pending slot
            }
            else
            {
                Assert.Equal(1, gd.RejectedCbii); // every subsequent frame fails CBII
            }
        }

        Assert.Equal(0, glintState.Slots[0].Confirmed ? 1 : 0);
        Assert.True(glintState.Slots[0].Active);
        // Exactly one slot (CueToken 1) was ever allocated for the glint; the next free token is 2.
        Assert.Equal(1u, glintState.Slots[0].CueToken);
        Assert.Equal(2u, glintState.NextCueToken);
        int confirmedGlintSlots = 0;
        for (int s = 0; s < spec.MaxThreatSlots; s++)
        {
            if (glintState.Slots[s].Active && glintState.Slots[s].Confirmed)
            {
                confirmedGlintSlots++;
            }
        }

        Assert.Equal(0, confirmedGlintSlots);

        // ---- Real closing threat in the SAME sunlit cloud scene: constant bearing (due North)
        // with range closing 5000 -> 3500 m in 0.4 s frames. Its direct irradiance grows as
        // 1/R^2 at zero LOS rate, so CBII confirms 3-of-5 on the fourth frame.
        MawsState threatState = MawsKernel.InitializeState();
        double[] ranges = { 5000.0, 4500.0, 4000.0, 3500.0 };
        int firstConfirmedFrame = -1;
        for (int i = 0; i < ranges.Length; i++)
        {
            RadiantPrimitive[] threat = { MakePrimitive(new Vec3d(0.0, ranges[i], 5000.0), SpectralBand.MwirCont, 120.0) };
            MawsKernel.Evaluate(spec, in threatState, threat, in env, sensor, LevelNorth, (i + 1) * 0.4, 0.4, out threatState, out MawsDiagnostics td);
            Assert.True(td.FrameExecuted);
            Assert.Equal(1, td.EvaluatedPrimitives);
            Assert.Equal(0, td.RejectedSun);
            Assert.Equal(0, td.RejectedFor);
            Assert.Equal(0, td.RejectedThreshold);
            Assert.Equal(0, td.RejectedCbii);
            if (td.ConfirmedCount > 0 && firstConfirmedFrame < 0)
            {
                firstConfirmedFrame = i + 1;
            }
        }

        Assert.Equal(4, firstConfirmedFrame);
        Assert.Equal(1, threatState.Slots[0].Confirmed ? 1 : 0);
        Assert.True(threatState.Slots[0].Active);
        Console.WriteLine($"PHASE4D1_GATES MAWS_GLINT cloudMwirRadiance={cloudMwirRadiance:F3}W/m2sr glintFrames=4 glintConfirmed=0 glintRejectedCbii={glintDiags[1].RejectedCbii + glintDiags[2].RejectedCbii + glintDiags[3].RejectedCbii} glintSlotConfirmed=false; sameSceneClosingThreatConfirmedAtFrame={firstConfirmedFrame} threatCueToken={threatState.Slots[0].CueToken}");
    }

    [Fact]
    public void IrMawsHazeSolarExclusionKeepsSolarDiskOutOfCbii()
    {
        // Moderate haze: visibility 0.45 km at 500 m altitude toward a 30 deg elevation sun
        // yields MwirCont sun transmittance ~5.1e-3, strictly inside the hardening band
        // (1e-4, 0.01). The previous "sunTau > 0.01" gate treated the sun as inactive here.
        Vec3d sensor = new(0.0, 0.0, 500.0);
        var sunDir = new Vec3d(0.0, Math.Cos(Math.PI / 6.0), Math.Sin(Math.PI / 6.0));
        OpticalEnvironment hazeEnv = ClearSkyEnv(visibilityKm: 0.45, sun: sunDir);
        double sunTau = OpticalPathIntegrator.ComputeSunTransmittance(SpectralBand.MwirCont, sensor, in hazeEnv);
        Assert.InRange(sunTau, 1e-4, 0.01);
        Assert.True(sunTau < 0.01, $"Haze sunTau {sunTau:E4} must be below the removed 0.01 gate so the test exercises the new >0 criterion.");
        Vec3d diskPos = OpticalPathIntegrator.ComputeSolarRayEndpoint(sensor, in hazeEnv, out double pathM);
        Assert.True(pathM > 10000.0);
        AssertVecNear(sunDir, new Vec3d((diskPos.X - sensor.X) / pathM, (diskPos.Y - sensor.Y) / pathM, (diskPos.Z - sensor.Z) / pathM), 1e-9);
        // A 60 W/m^2 solar disk primitive at the ray endpoint (intensity chosen so the
        // unattenuated irradiance at the sensor is 60 W/m^2) would be a very bright target.
        double diskIntensity = 60.0 * pathM * pathM;
        var spec = new MawsSpec
        {
            Kind = MawsKind.IrStaring,
            FramePeriodS = 0.2,
            DropTimeoutS = 5.0,
            ConfirmHitsK = 2,
            ConfirmWindowN = 3,
            DetectionThresholdWm2 = 1e-9,
            CbiiMinGrowthRatePerS = 0.0001,
        };
        Assert.Equal(-Math.PI, spec.AzimuthMinRad);
        Assert.Equal(Math.PI, spec.AzimuthMaxRad);
        MawsState state = MawsKernel.InitializeState();
        double[] scales = { 1.0, 1.2, 1.4, 1.6, 1.8 };
        for (int i = 0; i < scales.Length; i++)
        {
            // Same solar disk location, growing apparent intensity: without the exclusion
            // cone this constant-bearing, monotonically growing source satisfies CBII
            // 2-of-3 by the second frame (as the off-axis control below demonstrates).
            RadiantPrimitive[] disk = { MakePrimitive(diskPos, SpectralBand.MwirCont, diskIntensity * scales[i]) };
            MawsKernel.Evaluate(spec, in state, disk, in hazeEnv, sensor, LevelNorth, (i + 1) * 0.2, 0.2, out state, out MawsDiagnostics diag);
            Assert.True(diag.FrameExecuted);
            Assert.Equal(1, diag.EvaluatedPrimitives);
            Assert.Equal(1, diag.RejectedSun);
            Assert.Equal(0, diag.RejectedFor);
            Assert.Equal(0, diag.RejectedThreshold);
            Assert.Equal(0, diag.RejectedCbii);
            Assert.Equal(0, diag.ConfirmedCount);
        }

        int activeSlots = 0;
        int confirmedSlots = 0;
        for (int s = 0; s < spec.MaxThreatSlots; s++)
        {
            if (state.Slots[s].Active)
            {
                activeSlots++;
            }

            if (state.Slots[s].Active && state.Slots[s].Confirmed)
            {
                confirmedSlots++;
            }
        }

        Assert.Equal(0, activeSlots);
        Assert.Equal(0, confirmedSlots);
        Assert.Equal(1u, state.NextCueToken);

        // ---- Counterfactual: the same intensity ramp at a direction 8 deg off the sun (outside
        // the 3 deg exclusion cone) is NOT rejected by the sun rule and DOES confirm by frame 3.
        double delta = 8.0 * Math.PI / 180.0;
        Vec3d offSunDir = new(Math.Sin(delta), Math.Cos(delta) * sunDir.Y, Math.Cos(delta) * sunDir.Z);
        Vec3d offDiskPos = AddVec(sensor, new Vec3d(offSunDir.X * pathM, offSunDir.Y * pathM, offSunDir.Z * pathM));
        MawsState controlState = MawsKernel.InitializeState();
        int controlConfirmedFrame = -1;
        int controlSunRejections = 0;
        for (int i = 0; i < scales.Length; i++)
        {
            RadiantPrimitive[] controlDisk = { MakePrimitive(offDiskPos, SpectralBand.MwirCont, diskIntensity * scales[i]) };
            MawsKernel.Evaluate(spec, in controlState, controlDisk, in hazeEnv, sensor, LevelNorth, (i + 1) * 0.2, 0.2, out controlState, out MawsDiagnostics cd);
            controlSunRejections += cd.RejectedSun;
            Assert.Equal(0, cd.RejectedThreshold);
            if (cd.ConfirmedCount > 0 && controlConfirmedFrame < 0)
            {
                controlConfirmedFrame = i + 1;
            }
        }

        Assert.Equal(0, controlSunRejections);
        Assert.Equal(3, controlConfirmedFrame); // K=2 of N=3: confirmed on the third frame
        Assert.True(controlState.Slots[0].Confirmed);
        Assert.Equal(1u, controlState.Slots[0].CueToken);
        Console.WriteLine($"PHASE4D1_GATES MAWS_HAZE visKm=0.45 sunTau={sunTau:E4} sunRejectedFrames=5 sunConfirmed=0 activeSlots=0; offAxis8deg sunRejected=0 confirmedAtFrame={controlConfirmedFrame} cueToken={controlState.Slots[0].CueToken}");
    }

    [Fact]
    public void IrMawsBlindConesAndAzimuthBoundsMaskThreats()
    {
        OpticalEnvironment env = ClearSkyEnv();
        Vec3d sensorPos = new(0.0, 0.0, 5000.0);
        Assert.Equal(-Math.PI, new MawsSpec().AzimuthMinRad);
        Assert.Equal(Math.PI, new MawsSpec().AzimuthMaxRad);

        // 1) IR staring MAWS: default elevation FOR is +-45 deg, so a bright emitter directly
        //    overhead (zenith) or directly underneath (nadir) is rejected by the blind cones
        //    even though its irradiance is far above threshold.
        var irSpec = new MawsSpec
        {
            Kind = MawsKind.IrStaring,
            FramePeriodS = 0.2,
            ConfirmHitsK = 1,
            ConfirmWindowN = 1,
            DropTimeoutS = 0.6,
            CbiiMaxLosRateRadps = 0.02,
            CbiiMinGrowthRatePerS = 0.01,
            DetectionThresholdWm2 = 1e-10,
        };
        Assert.Equal(-Math.PI / 4.0, irSpec.ElevationMinRad);
        Assert.Equal(Math.PI / 4.0, irSpec.ElevationMaxRad);
        MawsState irState = MawsKernel.InitializeState();
        RadiantPrimitive[] zenithNadir =
        {
            MakePrimitive(new Vec3d(0.0, 0.0, 6000.0), SpectralBand.MwirCont, 500.0),
            MakePrimitive(new Vec3d(0.0, 0.0, 4000.0), SpectralBand.MwirCont, 500.0),
        };
        MawsKernel.Evaluate(irSpec, in irState, zenithNadir, in env, sensorPos, LevelNorth, 0.2, 0.2, out MawsState irOut, out MawsDiagnostics irDiag);
        Assert.True(irDiag.FrameExecuted);
        Assert.Equal(2, irDiag.EvaluatedPrimitives);
        Assert.Equal(2, irDiag.RejectedFor);
        Assert.Equal(0, irDiag.RejectedThreshold);
        Assert.Equal(0, irDiag.ConfirmedCount);
        Assert.Equal(1u, irOut.NextCueToken); // no pending/active slot allocated for the blind-cone emitters
        // Control: the same IR MAWS confirms an in-belt (+-45 deg elevation) constant-bearing,
        // growing threat over two frames (K=1 of N=1 confirms on the second hit).
        MawsState beltState = MawsKernel.InitializeState();
        MawsKernel.Evaluate(irSpec, in beltState, new[] { MakePrimitive(new Vec3d(0.0, 3000.0, 5000.0), SpectralBand.MwirCont, 300.0) }, in env, sensorPos, LevelNorth, 0.2, 0.2, out beltState, out MawsDiagnostics beltDiag1);
        Assert.Equal(0, beltDiag1.RejectedFor);
        Assert.Equal(1, beltDiag1.EvaluatedPrimitives);
        MawsKernel.Evaluate(irSpec, in beltState, new[] { MakePrimitive(new Vec3d(0.0, 3000.0, 5000.0), SpectralBand.MwirCont, 360.0) }, in env, sensorPos, LevelNorth, 0.4, 0.2, out beltState, out MawsDiagnostics beltDiag2);
        Assert.Equal(0, beltDiag2.RejectedFor);
        Assert.Equal(0, beltDiag2.RejectedCbii);
        Assert.Equal(1, beltDiag2.ConfirmedCount);
        Assert.True(beltState.Slots[0].Confirmed);
        Assert.Equal(1u, beltState.Slots[0].CueToken);

        // 2) Azimuth bounds masking. Front hemisphere [-pi/2, +pi/2] on a UVC MAWS:
        //    front (body +X = North) confirms; aft (body -X = South) is rejected as RejectedFor;
        //    the two beam-side boundary directions (+-90 deg = world East/West) confirm.
        var frontSpec = new MawsSpec
        {
            Kind = MawsKind.UvcSolarBlind,
            FramePeriodS = 0.2,
            DropTimeoutS = 0.6,
            DetectionThresholdWm2 = 1e-10,
            AzimuthMinRad = -Math.PI / 2.0,
            AzimuthMaxRad = Math.PI / 2.0,
        };
        MawsState frontState = MawsKernel.InitializeState();
        MawsKernel.Evaluate(frontSpec, in frontState, new[] { MakePrimitive(new Vec3d(0.0, 3000.0, 5000.0), SpectralBand.Uvc, 20.0) }, in env, sensorPos, LevelNorth, 0.2, 0.2, out MawsState afterFront, out MawsDiagnostics frontDiag);
        Assert.Equal(1, frontDiag.EvaluatedPrimitives);
        Assert.Equal(0, frontDiag.RejectedFor);
        Assert.Equal(1, frontDiag.ConfirmedCount);
        Assert.True(afterFront.Slots[0].Confirmed);
        Assert.True(afterFront.Slots[0].LosDirWorld.Y > 0.999);
        MawsKernel.Evaluate(frontSpec, in frontState, new[] { MakePrimitive(new Vec3d(0.0, -3000.0, 5000.0), SpectralBand.Uvc, 20.0) }, in env, sensorPos, LevelNorth, 0.2, 0.2, out MawsState afterAft, out MawsDiagnostics aftDiag);
        Assert.Equal(1, aftDiag.EvaluatedPrimitives);
        Assert.Equal(1, aftDiag.RejectedFor);
        Assert.Equal(0, aftDiag.ConfirmedCount);
        Assert.Equal(1u, afterAft.NextCueToken); // aft emitter never allocated a slot
        foreach (Vec3d side in new[] { new Vec3d(3000.0, 0.0, 5000.0), new Vec3d(-3000.0, 0.0, 5000.0) })
        {
            MawsState sideState = MawsKernel.InitializeState();
            MawsKernel.Evaluate(frontSpec, in sideState, new[] { MakePrimitive(side, SpectralBand.Uvc, 20.0) }, in env, sensorPos, LevelNorth, 0.2, 0.2, out MawsState sideOut, out MawsDiagnostics sideDiag);
            Assert.Equal(0, sideDiag.RejectedFor);
            Assert.Equal(1, sideDiag.ConfirmedCount);
            Assert.True(sideOut.Slots[0].Confirmed);
        }

        // Default full-azimuth bounds accept the aft emitter as well.
        var defaultSpec = new MawsSpec { Kind = MawsKind.UvcSolarBlind, FramePeriodS = 0.2, DropTimeoutS = 0.6, DetectionThresholdWm2 = 1e-10 };
        MawsState defaultState = MawsKernel.InitializeState();
        MawsKernel.Evaluate(defaultSpec, in defaultState, new[] { MakePrimitive(new Vec3d(0.0, -3000.0, 5000.0), SpectralBand.Uvc, 20.0) }, in env, sensorPos, LevelNorth, 0.2, 0.2, out MawsState defaultOut, out MawsDiagnostics defaultDiag);
        Assert.Equal(0, defaultDiag.RejectedFor);
        Assert.Equal(1, defaultDiag.ConfirmedCount);
        Assert.True(defaultOut.Slots[0].Confirmed);
        Assert.True(defaultOut.Slots[0].LosDirWorld.Y < -0.999);
        Console.WriteLine($"PHASE4D1_GATES MAWS_BLIND_AZIMUTH irZenithNadirRejected={irDiag.RejectedFor} irBeltConfirmed={beltDiag2.ConfirmedCount} frontConfirmed=1 aftRejectedFor={aftDiag.RejectedFor} sidesAccepted=2 defaultAftConfirmed=1");
    }

    [Fact]
    public void MawsAzimuthYamlRoundTripSchema2AndLegacySchema1BinaryDefaults()
    {
        const string defaultYaml = "role: maws\nkind: ir_staring\nframe_period_s: 0.3\ndrop_timeout_s: 0.6\nconfirm_hits_k: 3\nconfirm_window_n: 5\n";
        // 1) Default full-azimuth YAML keeps the legacy schema 1 and its exact 84-byte payload.
        byte[] defaultPack = ConfigBaker.Bake(defaultYaml);
        Assert.Equal(1, PackSectionVersion(defaultPack, 1));
        Assert.Equal(MawsPersistence.PayloadBytes, PackSectionPayloadLength(defaultPack, 1));
        Assert.Equal(84, MawsPersistence.PayloadBytes);
        Assert.Equal(100, MawsPersistence.Schema2PayloadBytes);
        SimDefSet defaultSet = SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>> { ["maws_default.simdef"] = defaultPack });
        MawsSpec defaultSpec = defaultSet.MawsSystems["maws_default.simdef"];
        Assert.Equal(MawsKind.IrStaring, defaultSpec.Kind);
        Assert.Equal(0.3, defaultSpec.FramePeriodS);
        Assert.Equal(0.6, defaultSpec.DropTimeoutS);
        Assert.Equal(-Math.PI, defaultSpec.AzimuthMinRad);
        Assert.Equal(Math.PI, defaultSpec.AzimuthMaxRad);
        Assert.Equal(defaultPack, ConfigBaker.Bake(defaultYaml));
        byte[] defaultPayload = defaultPack.AsSpan(PackSectionPayloadOffset(defaultPack, 1), MawsPersistence.PayloadBytes).ToArray();
        // Explicitly authoring the two default bounds does not promote the pack to schema 2.
        string explicitDefaultYaml = defaultYaml + "azimuth_min_rad: -3.141592653589793\nazimuth_max_rad: 3.141592653589793\n";
        byte[] explicitDefaultPack = ConfigBaker.Bake(explicitDefaultYaml);
        Assert.Equal(1, PackSectionVersion(explicitDefaultPack, 1));
        Assert.Equal(MawsPersistence.PayloadBytes, PackSectionPayloadLength(explicitDefaultPack, 1));
        Assert.Equal(defaultPack, explicitDefaultPack);

        // Legacy schema-1 binary payload still reads as full azimuth coverage, and a legacy
        // payload is never accepted as schema 2 (nor a schema-2 payload as schema 1).
        MawsSpec legacyRead = MawsPersistence.Read(defaultPayload, 1);
        Assert.Equal(-Math.PI, legacyRead.AzimuthMinRad);
        Assert.Equal(Math.PI, legacyRead.AzimuthMaxRad);
        Assert.Equal(0.3, legacyRead.FramePeriodS);
        Assert.Equal(MawsKind.IrStaring, legacyRead.Kind);
        Assert.Throws<InvalidDataException>(() => MawsPersistence.Read(defaultPayload, 2));
        var truncatedLegacy = defaultPayload.AsSpan(0, MawsPersistence.PayloadBytes - 1).ToArray();
        Assert.Throws<InvalidDataException>(() => MawsPersistence.Read(truncatedLegacy, 1));
        Assert.Throws<InvalidDataException>(() => MawsPersistence.Read(truncatedLegacy, 2));

        // 2) Non-default azimuth mask bakes to schema 2: legacy 84 bytes + two trailing LE f64s.
        const double minAz = -Math.PI / 2.0;
        const double maxAz = Math.PI / 3.0;
        string maskedYaml = defaultYaml
            + "azimuth_min_rad: " + minAz.ToString("R", System.Globalization.CultureInfo.InvariantCulture) + "\n"
            + "azimuth_max_rad: " + maxAz.ToString("R", System.Globalization.CultureInfo.InvariantCulture) + "\n";
        byte[] maskedPack = ConfigBaker.Bake(maskedYaml);
        Assert.Equal(2, PackSectionVersion(maskedPack, 1));
        Assert.Equal(MawsPersistence.Schema2PayloadBytes, PackSectionPayloadLength(maskedPack, 1));
        int maskedOffset = PackSectionPayloadOffset(maskedPack, 1);
        byte[] maskedPayload = maskedPack.AsSpan(maskedOffset, MawsPersistence.Schema2PayloadBytes).ToArray();
        // Schema 2 is byte-identical to schema 1 over the prefix, then appends min/max azimuth.
        Assert.True(maskedPayload.AsSpan(0, MawsPersistence.PayloadBytes).SequenceEqual(defaultPayload), "Schema-2 MAWS payload must keep the legacy schema-1 prefix unchanged.");
        Assert.Equal(minAz, BinaryPrimitives.ReadDoubleLittleEndian(maskedPayload.AsSpan(MawsPersistence.PayloadBytes, sizeof(double))));
        Assert.Equal(maxAz, BinaryPrimitives.ReadDoubleLittleEndian(maskedPayload.AsSpan(MawsPersistence.PayloadBytes + sizeof(double), sizeof(double))));
        SimDefSet maskedSet = SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>> { ["maws_masked.simdef"] = maskedPack });
        MawsSpec maskedSpec = maskedSet.MawsSystems["maws_masked.simdef"];
        Assert.Equal(minAz, maskedSpec.AzimuthMinRad);
        Assert.Equal(maxAz, maskedSpec.AzimuthMaxRad);
        Assert.Equal(MawsKind.IrStaring, maskedSpec.Kind);
        Assert.Equal(0.3, maskedSpec.FramePeriodS);
        Assert.Equal(0.6, maskedSpec.DropTimeoutS);
        Assert.Equal(maskedPack, ConfigBaker.Bake(maskedYaml));
        MawsSpec maskedRead = MawsPersistence.Read(maskedPayload, 2);
        Assert.Equal(minAz, maskedRead.AzimuthMinRad);
        Assert.Equal(maxAz, maskedRead.AzimuthMaxRad);
        Assert.Throws<InvalidDataException>(() => MawsPersistence.Read(maskedPayload, 1));
        Assert.Throws<InvalidDataException>(() => MawsPersistence.Read(maskedPayload.AsSpan(0, MawsPersistence.Schema2PayloadBytes - 1).ToArray(), 2));
        // A schema-2 payload with invalid bounds (min >= max) is rejected at load.
        byte[] invalidBounds = (byte[])maskedPayload.Clone();
        BinaryPrimitives.WriteDoubleLittleEndian(invalidBounds.AsSpan(MawsPersistence.PayloadBytes, sizeof(double)), 1.0);
        BinaryPrimitives.WriteDoubleLittleEndian(invalidBounds.AsSpan(MawsPersistence.PayloadBytes + sizeof(double), sizeof(double)), 0.5);
        Assert.Throws<InvalidDataException>(() => MawsPersistence.Read(invalidBounds, 2));

        // 3) YAML directory round-trip through ConfigBaker.VerifyDirectory.
        string tempDir = Path.Combine(Path.GetTempPath(), $"skydwell_4d1_maws_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            File.WriteAllText(Path.Combine(tempDir, "maws_default.yaml"), defaultYaml);
            File.WriteAllText(Path.Combine(tempDir, "maws_masked.yaml"), maskedYaml);
            SimDefSet dirSet = ConfigBaker.VerifyDirectory(tempDir);
            Assert.Equal(-Math.PI, dirSet.MawsSystems["maws_default.simdef"].AzimuthMinRad);
            Assert.Equal(Math.PI, dirSet.MawsSystems["maws_default.simdef"].AzimuthMaxRad);
            Assert.Equal(minAz, dirSet.MawsSystems["maws_masked.simdef"].AzimuthMinRad);
            Assert.Equal(maxAz, dirSet.MawsSystems["maws_masked.simdef"].AzimuthMaxRad);
            // Malformed azimuth bounds are rejected at bake time.
            foreach (string badYaml in new[]
            {
                "role: maws\nazimuth_min_rad: 1.0\nazimuth_max_rad: 0.5\n",
                "role: maws\nazimuth_min_rad: 0.0\nazimuth_max_rad: 0.0\n",
                "role: maws\nazimuth_min_rad: -4.0\nazimuth_max_rad: 1.0\n",
                "role: maws\nazimuth_min_rad: -1.0\nazimuth_max_rad: 4.0\n",
            })
            {
                string badPath = Path.Combine(tempDir, "bad_az.yaml");
                File.WriteAllText(badPath, badYaml);
                Assert.Throws<InvalidDataException>(() => ConfigBaker.VerifyDirectory(tempDir));
                File.Delete(badPath);
            }
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }

        Console.WriteLine($"PHASE4D1_GATES MAWS_PERSIST defaultSchema=1 payloadBytes={MawsPersistence.PayloadBytes} defaultAz=(-pi,+pi) explicitDefaultSchema=1 maskedSchema=2 maskedBytes={MawsPersistence.Schema2PayloadBytes} maskedAz=({maskedSpec.AzimuthMinRad:F4},{maskedSpec.AzimuthMaxRad:F4}) legacyReadDefaults=true");
    }

    [Fact]
    public void DanglingMawsAndLwrSensorMountsAreRejectedByVerifyMountListAndVerifyDirectory()
    {
        foreach (string kind in new[] { "maws", "lwr" })
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"skydwell_4d1_mount_{kind}_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                string danglingYaml = BaseAirframeYaml() + "\n" + $"""
                    sensor_mounts:
                      - kind: {kind}
                        asset: missing-{kind}.simdef
                        offset_body_m: [0.0, 0.0, 0.0]
                    """;
                File.WriteAllText(Path.Combine(tempDir, "airframe.yaml"), danglingYaml);
                Assert.Throws<InvalidDataException>(() => ConfigBaker.VerifyDirectory(tempDir));
                // The same dangling mount also fails the explicit SimDef.VerifySensorMounts check.
                byte[] airframePack = ConfigBaker.Bake(danglingYaml);
                SimDefSet set = SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>> { ["airframe.simdef"] = airframePack });
                Assert.Single(set.Airframes["airframe.simdef"].SensorMounts);
                Assert.Equal(kind == "maws" ? SensorMountKind.Maws : SensorMountKind.Lwr, set.Airframes["airframe.simdef"].SensorMounts[0].Kind);
                InvalidDataException direct = Assert.Throws<InvalidDataException>(() => set.VerifySensorMounts());
                Assert.Contains("Sensor mount does not resolve to a compatible asset.", direct.Message);

                // A mount whose asset exists under the WRONG role (an IRST pack referenced as a
                // MAWS/LWR asset) is equally rejected as incompatible.
                File.Delete(Path.Combine(tempDir, "airframe.yaml"));
                File.WriteAllText(Path.Combine(tempDir, "irst.yaml"), "role: irst\nsearch_frame_period_s: 2.0\n");
                string wrongKindYaml = BaseAirframeYaml() + "\n" + $"""
                    sensor_mounts:
                      - kind: {kind}
                        asset: irst.simdef
                        offset_body_m: [0.0, 0.0, 0.0]
                    """;
                File.WriteAllText(Path.Combine(tempDir, "airframe.yaml"), wrongKindYaml);
                Assert.Throws<InvalidDataException>(() => ConfigBaker.VerifyDirectory(tempDir));
            }
            finally
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }

        Console.WriteLine("PHASE4D1_GATES MAWS_LWR_DANGLING_MOUNTS mawsVerifyDirectoryRejected=true mawsVerifyMountListRejected=true lwrVerifyDirectoryRejected=true lwrVerifyMountListRejected=true wrongRoleMountRejected=true");
    }

    [Fact]
    public void KernelEvaluationValidatesEnvironmentAttitudeAndPriorAccumulators()
    {
        OpticalEnvironment env = ClearSkyEnv();
        OpticalEnvironment nullEnv = null!;
        Vec3d sensorPos = new(0.0, 0.0, 5000.0);
        var irstSpec = new IrstSpec();
        IrstState irstState = IrstKernel.InitializeState();
        var irstCmd = new IrstCommand { Mode = IrstMode.Search };
        var mawsSpec = new MawsSpec();
        MawsState mawsState = MawsKernel.InitializeState();
        var lwrSpec = new LwrSpec();
        LwrState lwrState = LwrKernel.InitializeState();
        RadiantPrimitive[] noPrims = Array.Empty<RadiantPrimitive>();
        LaserEmission[] noBeams = Array.Empty<LaserEmission>();

        // Null environments are rejected up-front by every kernel.
        Assert.Throws<ArgumentNullException>(() => IrstKernel.Evaluate(irstSpec, in irstState, in irstCmd, noPrims, in nullEnv, sensorPos, LevelNorth, 1.0, 0.1, out _, out _, out _, out _));
        Assert.Throws<ArgumentNullException>(() => MawsKernel.Evaluate(mawsSpec, in mawsState, noPrims, in nullEnv, sensorPos, LevelNorth, 1.0, 0.1, out _, out _));
        Assert.Throws<ArgumentNullException>(() => LwrKernel.Evaluate(lwrSpec, in lwrState, noBeams, in nullEnv, sensorPos, LevelNorth, 1.0, out _, out _));

        // Non-finite and non-unit sensor attitudes are rejected up-front by every kernel.
        Quatd[] badQuats =
        {
            default(Quatd),                                  // zero quaternion (norm 0)
            new Quatd(double.NaN, 0.0, 0.0, 1.0),            // NaN component
            new Quatd(0.0, 0.0, 0.0, 2.0),                   // scaled identity (norm 4)
        };
        foreach (Quatd bad in badQuats)
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => IrstKernel.Evaluate(irstSpec, in irstState, in irstCmd, noPrims, in env, sensorPos, bad, 1.0, 0.1, out _, out _, out _, out _));
            Assert.Throws<ArgumentOutOfRangeException>(() => MawsKernel.Evaluate(mawsSpec, in mawsState, noPrims, in env, sensorPos, bad, 1.0, 0.1, out _, out _));
            Assert.Throws<ArgumentOutOfRangeException>(() => LwrKernel.Evaluate(lwrSpec, in lwrState, noBeams, in env, sensorPos, bad, 1.0, out _, out _));
        }

        // Non-finite / negative prior time accumulators are rejected instead of silently
        // propagating NaN timing or resetting cadence.
        foreach (double badAccumulator in new[] { double.NaN, double.PositiveInfinity, -0.01 })
        {
            IrstState badFrame = irstState with { FrameAccumulatorS = badAccumulator };
            Assert.Throws<ArgumentOutOfRangeException>(() => IrstKernel.Evaluate(irstSpec, in badFrame, in irstCmd, noPrims, in env, sensorPos, LevelNorth, 1.0, 0.1, out _, out _, out _, out _));
            IrstState badCooldown = irstState with { LrfCooldownRemainingS = badAccumulator };
            Assert.Throws<ArgumentOutOfRangeException>(() => IrstKernel.Evaluate(irstSpec, in badCooldown, in irstCmd, noPrims, in env, sensorPos, LevelNorth, 1.0, 0.1, out _, out _, out _, out _));
            MawsState badMaws = mawsState with { FrameAccumulatorS = badAccumulator };
            Assert.Throws<ArgumentOutOfRangeException>(() => MawsKernel.Evaluate(mawsSpec, in badMaws, noPrims, in env, sensorPos, LevelNorth, 1.0, 0.1, out _, out _));
            LwrState badLwr = lwrState with { LastEvaluateTimeS = badAccumulator };
            Assert.Throws<ArgumentOutOfRangeException>(() => LwrKernel.Evaluate(lwrSpec, in badLwr, noBeams, in env, sensorPos, LevelNorth, 1.0, out _, out _));
        }

        // A valid evaluation with the same inputs still succeeds, so the validation does not
        // reject well-formed zero/default state.
        IrstKernel.Evaluate(irstSpec, in irstState, in irstCmd, noPrims, in env, sensorPos, LevelNorth, 1.0, 0.1, out _, out _, out _, out IrstDiagnostics irstDiag);
        MawsKernel.Evaluate(mawsSpec, in mawsState, noPrims, in env, sensorPos, LevelNorth, 1.0, 0.1, out _, out MawsDiagnostics mawsDiag);
        LwrKernel.Evaluate(lwrSpec, in lwrState, noBeams, in env, sensorPos, LevelNorth, 1.0, out _, out LwrDiagnostics lwrDiag);
        Assert.False(irstDiag.FrameExecuted);
        Assert.False(mawsDiag.FrameExecuted);
        Assert.Equal(0, lwrDiag.EvaluatedBeams);

        Console.WriteLine("PHASE4D1_GATES KERNEL_VALIDATION nullEnvironmentRejected=3 nonUnitOrNaNAttitudeRejected=9 invalidPriorAccumulatorsRejected=12 validDefaultStateAccepted=true");
    }

    [Fact]
    public void IrstSearchModeFireCommandNeverFiresLrfWhileSttFiresAndHonoursCooldown()
    {
        var spec = new IrstSpec
        {
            HasLrf = true,
            LrfBand = SpectralBand.Laser1540,
            LrfCooldownS = 0.5,
            LrfPointingJitterRad = 0.0,
            LrfMaxRangeM = 20000.0,
            LrfMinReturnIrradianceWm2 = 1e-12,
            SensitivityThresholdWm2 = 1e-12,
            SearchFramePeriodS = 2.0,
            SttRateHz = 20.0,
            SearchAngleNoiseRad = 0.0,
            SttAngleNoiseRad = 0.0,
        };
        OpticalEnvironment env = ClearSkyEnv();
        Vec3d sensorPos = new(0.0, 0.0, 5000.0);
        RadiantPrimitive[] target = { MakePrimitive(new Vec3d(0.0, 10000.0, 5000.0), SpectralBand.MwirCont, 500.0, areaM2: 4.0, radiusM: 1.0) };
        var cue = new Vec3d(0.0, 1.0, 0.0);

        // Search mode with FireLrf=true and a valid cue: the target is detected, but a search
        // scan is not a dedicated STT track, so the LRF must not fire or emit and no range is
        // reported. This is the mode gate that previously allowed (Mode==Stt || hasCue).
        var searchCmd = new IrstCommand { Mode = IrstMode.Search, CueDirectionWorld = cue, FireLrf = true };
        IrstState searchState = IrstKernel.InitializeState();
        bool searchEverFired = false;
        bool searchEverEmitted = false;
        bool searchEverRange = false;
        int searchExecutions = 0;
        for (int tick = 1; tick <= 500; tick++)
        {
            double t = tick * 0.01;
            IrstKernel.Evaluate(spec, in searchState, in searchCmd, target, in env, sensorPos, LevelNorth, t, 0.01,
                out searchState, out DetectionMeasurement searchDet, out LaserEmission searchLrf, out IrstDiagnostics searchDiag);
            if (searchDiag.FrameExecuted)
            {
                searchExecutions++;
                Assert.True(searchDiag.Detected, "Clear-sky 10 km target should be detected on each 2 s search frame.");
                Assert.True((searchDet.Mask & (MeasurementMask.Azimuth | MeasurementMask.Elevation)) == (MeasurementMask.Azimuth | MeasurementMask.Elevation));
            }

            searchEverFired |= searchDiag.LrfFired;
            searchEverEmitted |= searchLrf.Emitting;
            searchEverRange |= (searchDet.Mask & MeasurementMask.Range) != 0;
            Assert.Equal(0.0, searchState.LrfCooldownRemainingS);
        }

        Assert.Equal(2, searchExecutions); // at t = 2.0 s and t = 4.0 s
        Assert.False(searchEverFired);
        Assert.False(searchEverEmitted);
        Assert.False(searchEverRange);

        // STT with the same cue and a fresh state fires on its first executed frame and
        // reports the true target range.
        var sttCmd = new IrstCommand { Mode = IrstMode.Stt, CueDirectionWorld = cue, FireLrf = true };
        IrstState sttState = IrstKernel.InitializeState();
        IrstKernel.Evaluate(spec, in sttState, in sttCmd, target, in env, sensorPos, LevelNorth, 0.05, 0.05,
            out sttState, out DetectionMeasurement sttDet, out LaserEmission sttLrf, out IrstDiagnostics sttDiag);
        Assert.True(sttDiag.FrameExecuted);
        Assert.True(sttDiag.Detected);
        Assert.True(sttDiag.LrfFired);
        Assert.True(sttLrf.Emitting);
        Assert.Equal(SpectralBand.Laser1540, sttLrf.Band);
        Assert.False(sttDiag.LrfFalseShortReturn);
        Assert.False(sttDiag.LrfMissedTarget);
        Assert.True((sttDet.Mask & MeasurementMask.Range) != 0);
        Assert.Equal(10000.0, sttDet.RangeM, 6);
        Assert.Equal(spec.LrfCooldownS, sttState.LrfCooldownRemainingS, 9);

        // Second STT frame (t = 0.10 s, 0.05 s after the shot) inside the 0.5 s cooldown:
        // bearing-only update, no emission, no stale Range.
        IrstKernel.Evaluate(spec, in sttState, in sttCmd, target, in env, sensorPos, LevelNorth, 0.10, 0.05,
            out IrstState cooled, out DetectionMeasurement cooledDet, out LaserEmission cooledLrf, out IrstDiagnostics cooledDiag);
        Assert.True(cooledDiag.FrameExecuted);
        Assert.True(cooledDiag.Detected);
        Assert.False(cooledDiag.LrfFired);
        Assert.False(cooledLrf.Emitting);
        Assert.True((cooledDet.Mask & MeasurementMask.Range) == 0);
        Assert.Equal(0.0, cooledDet.RangeM);
        Assert.Equal(0.45, cooled.LrfCooldownRemainingS, 9);

        // Third STT frame after the cooldown expires: fires again.
        IrstKernel.Evaluate(spec, in cooled, in sttCmd, target, in env, sensorPos, LevelNorth, 0.56, 0.46,
            out IrstState refired, out DetectionMeasurement refiredDet, out LaserEmission refiredLrf, out IrstDiagnostics refiredDiag);
        Assert.True(refiredDiag.FrameExecuted);
        Assert.True(refiredDiag.LrfFired);
        Assert.True(refiredLrf.Emitting);
        Assert.True((refiredDet.Mask & MeasurementMask.Range) != 0);
        Assert.Equal(10000.0, refiredDet.RangeM, 6);
        Assert.Equal(spec.LrfCooldownS, refired.LrfCooldownRemainingS, 9);
        Console.WriteLine($"PHASE4D1_GATES IRST_LRF_MODE_GATE searchExecutions={searchExecutions} searchFired=false searchEmitted=false searchRange=false sttFired=true sttRange={sttDet.RangeM:F1}m cooldownBlockedSecondFrame=true cooldownRemainingAfterBlock=0.45 refiredAfterCooldown=true");
    }

    [Fact]
    public void SimWorldCausalMawsCueSlewsDircmAndBreaksGen2IrSeekerLock()
    {
        // An afterburner-lit airframe carries a UV-C MAWS at [0,0,-0.5] and a laser DIRCM at
        // [0,0.5,-0.5]; an inbound Gen-2 rosette IR-seeker missile (2.0 s motor) chases it from
        // 3 km ahead at 300 m/s. SetDircmCue is NEVER called: only MAWS confirmation may slew
        // the turret and break the seeker's lock.
        const int FirstMawsFrameTick = 30; // 0.3 s frame period at dt = 0.01
        SimDefSet BuildWorldAssets(bool withMaws) => BuildAssets(
            ("airframe.simdef", withMaws ? AirframeMawsDircmLaserYaml() : AirframeDircmOnlyLaserYaml()),
            ("maws_uvc.simdef", MawsUvcYaml(framePeriodS: 0.3)),
            ("dircm.simdef", DircmYaml(fineCamera: false)),
            ("missile.simdef", IrSeekerMissileYaml("gen2_rosette", burnTimeS: 2.0)));
        (SimWorld World, EntityHandle Air, EntityHandle Missile) Spawn(SimDefSet assets)
        {
            SimWorld w = SimWorld.CreateMultiBody(0.01, 11UL, 8, 64, assets.ConfigSetHash);
            var airInit = new FlightState(new Vec3d(0.0, 0.0, 5000.0), default, LevelNorth, default);
            EntityHandle air = w.SpawnAirframe(assets, "airframe.simdef", "air.simdef", null, in airInit, faction: 1);
            w.SetAirframeInput(air, new PlayerInput { ThrottleLin = 0.85 });
            var misInit = new OrdnanceState(new Vec3d(0.0, 3000.0, 5000.0), new Vec3d(0.0, -300.0, 0.0),
                FrameRotation.BodyToWorld(Math.PI, 0.0, 0.0), default, 0.0);
            EntityHandle missile = w.SpawnOrdnance(assets, "missile.simdef", "air.simdef", in misInit, faction: 2);
            return (w, air, missile);
        }

        // ---- Causal run.
        SimDefSet causalAssets = BuildWorldAssets(withMaws: true);
        IrSeekerSpec gen2 = causalAssets.Ordnances["missile.simdef"].IrSeeker!;
        Assert.Equal(IrSeekerKind.Gen2Rosette, gen2.Kind);
        MawsSpec mSpec = causalAssets.MawsSystems["maws_uvc.simdef"];
        Assert.Equal(MawsKind.UvcSolarBlind, mSpec.Kind);
        (SimWorld world, EntityHandle air, EntityHandle missile) = Spawn(causalAssets);
        PlayerInput input = new() { ThrottleLin = 0.85 };
        bool lockedAt29 = false, dazzledAt29 = false;
        int firstLockedTick = -1;
        int lastLockedTick = -1;
        int firstMawsConfirmTick = -1;
        int firstEngagedTick = -1;
        int firstDazzledTick = -1;
        int lostDazzledTicks = 0;
        int steadyEngagedTicks = 0;
        uint mawsToken = 0;
        uint dircmToken = 0;
        double jamAtDazzle = 0.0;
        bool beamValidAtDazzle = false;
        bool beamAimedAtMissileAtEngage = false;
        double maxSeekerLosToBeamDot = 0.0;
        for (int tick = 1; tick <= 80; tick++)
        {
            SimWorld.AdvanceSteps(ref world, in input, 1, 0.01);
            Assert.True(world.TryGetMawsState(air, out MawsState maws, out MawsDiagnostics mawsDiag));
            Assert.True(world.TryGetDircmState(air, out DircmState dircm));
            Assert.True(world.TryGetDircmBeam(air, out DircmBeam beam));
            Assert.True(world.TryGetDircmDiagnostics(air, out DircmDiagnostics dircmDiag));
            Assert.True(world.TryGetIrSeekerState(missile, out IrSeekerState seeker, out IrSeekerDiagnostics seekerDiag));
            if (seeker.Phase == IrSeekerPhase.Locked)
            {
                lastLockedTick = tick;
                if (firstLockedTick < 0)
                {
                    firstLockedTick = tick;
                }
            }

            if (tick == FirstMawsFrameTick - 1)
            {
                lockedAt29 = seeker.Phase == IrSeekerPhase.Locked;
                dazzledAt29 = seekerDiag.Dazzled;
            }

            if (tick < FirstMawsFrameTick)
            {
                // No UV-C MAWS frame has executed yet: nothing confirmed, no cue accepted,
                // turret idle, no beam, seeker not dazzled.
                Assert.Equal(0, mawsDiag.ConfirmedCount);
                Assert.False(dircm.Engaged);
                Assert.False(beam.Emitting);
                Assert.False(dircmDiag.CueAccepted);
                Assert.False(dircmDiag.InFieldOfRegard);
                Assert.False(seekerDiag.Dazzled);
                Assert.Equal(0.0, seekerDiag.JamIrradianceWm2);
            }

            if (mawsDiag.ConfirmedCount > 0 && firstMawsConfirmTick < 0)
            {
                firstMawsConfirmTick = tick;
            }

            if (tick >= FirstMawsFrameTick && firstEngagedTick < 0 && dircm.Engaged)
            {
                firstEngagedTick = tick;
                dircmToken = dircm.ActiveCueToken;
                int slotA = -1;
                for (int s = 0; s < mSpec.MaxThreatSlots; s++)
                {
                    if (maws.Slots[s].Active && maws.Slots[s].Confirmed)
                    {
                        slotA = s;
                        mawsToken = maws.Slots[s].CueToken;
                    }
                }

                Assert.True(slotA >= 0, "DIRCM cannot engage before a MAWS slot is confirmed.");
                Assert.Equal(mawsToken, dircmToken);
                // The cue stored in the DIRCM state is exactly the MAWS threat LOS (unit vector).
                AssertVecNear(maws.Slots[slotA].LosDirWorld, dircm.CueDirectionWorld, 1e-12);
                Assert.True(dircmDiag.CueAccepted);
                Assert.True(dircmDiag.InFieldOfRegard);
                // And the emitted beam is aimed at the actual missile position (not a stale cue).
                Assert.True(world.TryGetAirframeState(air, out FlightState fsNow, out _));
                Assert.True(world.TryGetOrdnanceState(missile, out OrdnanceState misNow, out _));
                Vec3d turretWorldOffset = FrameRotation.Rotate(fsNow.BodyToWorld, new Vec3d(0.0, 0.5, -0.5));
                Vec3d turretPos = AddVec(fsNow.PositionM, turretWorldOffset);
                Vec3d toMissileNow = UnitVec(SubVec(misNow.PositionM, turretPos));
                maxSeekerLosToBeamDot = DotProduct(beam.DirectionWorld, toMissileNow);
                beamAimedAtMissileAtEngage = maxSeekerLosToBeamDot > 0.9995;
                Assert.InRange(Math.Abs(dircmDiag.CueAzimuthRad), 0.0, 0.02);
                Assert.InRange(dircmDiag.CueElevationRad, -0.01, 0.01);
            }

            if (tick >= FirstMawsFrameTick)
            {
                if (dircm.Engaged)
                {
                    steadyEngagedTicks++;
                    Assert.Equal(dircmToken, dircm.ActiveCueToken);
                }

                if (seekerDiag.Dazzled && firstDazzledTick < 0)
                {
                    firstDazzledTick = tick;
                    jamAtDazzle = seekerDiag.JamIrradianceWm2;
                    beamValidAtDazzle = beam.Valid;
                }
            }

            if (firstDazzledTick >= 0 && tick >= firstDazzledTick)
            {
                // Once dazzled the seeker never recovers while the laser holds it: lock stays
                // broken, the tone is gone and the in-band on-dome irradiance is above threshold.
                Assert.True(seekerDiag.Dazzled, $"tick {tick}: expected sustained dazzle while DIRCM beam is on target.");
                Assert.Equal(IrSeekerPhase.Lost, seeker.Phase);
                Assert.False(seekerDiag.Tone);
                Assert.True(seekerDiag.JamIrradianceWm2 >= gen2.LaserDazzleThresholdWm2,
                    $"tick {tick}: jam irradiance {seekerDiag.JamIrradianceWm2:E3} must exceed {gen2.LaserDazzleThresholdWm2:E3} W/m2.");
                lostDazzledTicks++;
            }
        }

        Assert.True(lockedAt29, "Missile seeker must hold lock on the afterburner-lit airframe before any DIRCM cue.");
        Assert.False(dazzledAt29);
        Assert.True(firstLockedTick >= 1 && firstLockedTick < FirstMawsFrameTick);
        Assert.Equal(FirstMawsFrameTick - 1, lastLockedTick); // lock drops on the very first MAWS/DIRCM tick
        Assert.Equal(FirstMawsFrameTick, firstMawsConfirmTick);
        Assert.Equal(FirstMawsFrameTick, firstEngagedTick);
        Assert.Equal(1u, mawsToken);
        Assert.Equal(1u, dircmToken);
        Assert.Equal(FirstMawsFrameTick, firstDazzledTick);
        Assert.True(beamValidAtDazzle, "DIRCM beam must be valid (aimed, in FOR, transmitting) on the tick the seeker is dazzled.");
        Assert.True(beamAimedAtMissileAtEngage, $"Beam must aim at the actual missile at first engagement; dot={maxSeekerLosToBeamDot:F6}.");
        Assert.True(jamAtDazzle >= 1e-2, $"On-dome in-band laser irradiance {jamAtDazzle:E3} W/m2 should be far above the 1e-3 dazzle threshold.");
        Assert.Equal(51, lostDazzledTicks);   // ticks 30..80 inclusive
        Assert.Equal(51, steadyEngagedTicks);
        Assert.True(world.TryGetIrSeekerState(missile, out IrSeekerState finalSeeker, out IrSeekerDiagnostics finalSeekerDiag));
        Assert.Equal(IrSeekerPhase.Lost, finalSeeker.Phase);
        Assert.True(finalSeekerDiag.Dazzled);
        Assert.False(finalSeekerDiag.Tone);
        Assert.True(world.TryGetDircmBeam(air, out DircmBeam finalBeam));
        Assert.True(finalBeam.Emitting && finalBeam.Valid);

        // ---- Counterfactual: identical airframe and inbound missile, but NO MAWS mounted.
        // Without a cue source the DIRCM stays idle and the seeker holds lock, undazzled, for
        // the whole window: the lock break above is caused by MAWS -> DIRCM cueing.
        SimDefSet controlAssets = BuildWorldAssets(withMaws: false);
        (SimWorld control, EntityHandle ctrlAir, EntityHandle ctrlMissile) = Spawn(controlAssets);
        bool ctrlEverEngaged = false;
        bool ctrlEverDazzled = false;
        int ctrlLastLockedTick = -1;
        for (int tick = 1; tick <= 80; tick++)
        {
            SimWorld.AdvanceSteps(ref control, in input, 1, 0.01);
            Assert.True(control.TryGetDircmState(ctrlAir, out DircmState ctrlDircm));
            Assert.True(control.TryGetDircmBeam(ctrlAir, out DircmBeam ctrlBeam));
            Assert.True(control.TryGetIrSeekerState(ctrlMissile, out IrSeekerState ctrlSeeker, out IrSeekerDiagnostics ctrlDiag));
            ctrlEverEngaged |= ctrlDircm.Engaged;
            ctrlEverDazzled |= ctrlDiag.Dazzled;
            if (ctrlSeeker.Phase == IrSeekerPhase.Locked)
            {
                ctrlLastLockedTick = tick;
            }

            Assert.False(ctrlDircm.Engaged);
            Assert.False(ctrlBeam.Emitting);
            Assert.False(ctrlDiag.Dazzled);
            Assert.Equal(0.0, ctrlDiag.JamIrradianceWm2);
        }

        Assert.False(ctrlEverEngaged);
        Assert.False(ctrlEverDazzled);
        Assert.Equal(80, ctrlLastLockedTick);
        Console.WriteLine($"PHASE4D1_GATES CAUSAL_IR_SEEKER firstLockedTick={firstLockedTick} lockedBeforeCue(tick29)={lockedAt29} undazzledBeforeCue={!dazzledAt29} mawsConfirmTick={firstMawsConfirmTick} dircmEngageTick={firstEngagedTick} mawsToken={mawsToken} activeCueToken={dircmToken} beamValidAtDazzle={beamValidAtDazzle} beamAimDot={maxSeekerLosToBeamDot:F6} firstDazzledTick={firstDazzledTick} jam={jamAtDazzle:E3}W/m2 lockDroppedAtTick={lastLockedTick} lostDazzledTicks={lostDazzledTicks}; noMawsControl: engaged=false dazzled=false lastLockedTick={ctrlLastLockedTick}");
    }

    [Fact]
    public void SimWorldTwoThreatDircmArbitratesOneActiveTokenPerTurretAndLeavesSecondMissileLocked()
    {
        // Two inbound Gen-2 IR-seeker missiles burn inside a full-azimuth UV-C MAWS field:
        //   Threat A: directly ahead (North, turret cue az ~ 0 rad).
        //   Threat B: 31 deg right of North (turret cue az ~ +0.54 rad), inbound on the airframe.
        // MAWS exposes two confirmed slots with distinct CueTokens. The single DIRCM turret
        // acquires the FIRST confirmed slot and must hold that token while both stay confirmed:
        // it slews onto and dazzles the token owner only; the other missile stays Locked.
        SimDefSet assets = BuildAssets(
            ("airframe.simdef", AirframeMawsDircmLaserYaml()),
            ("maws_uvc.simdef", MawsUvcYaml(framePeriodS: 0.3)),
            ("dircm.simdef", DircmYaml(fineCamera: false)),
            ("missile.simdef", IrSeekerMissileYaml("gen2_rosette", burnTimeS: 2.5)));
        MawsSpec mSpec = assets.MawsSystems["maws_uvc.simdef"];
        SimWorld world = SimWorld.CreateMultiBody(0.01, 13UL, 12, 64, assets.ConfigSetHash);
        var airInit = new FlightState(new Vec3d(0.0, 0.0, 5000.0), default, LevelNorth, default);
        EntityHandle air = world.SpawnAirframe(assets, "airframe.simdef", "air.simdef", null, in airInit, faction: 1);
        world.SetAirframeInput(air, new PlayerInput { ThrottleLin = 0.85 });
        var misAInit = new OrdnanceState(new Vec3d(0.0, 3000.0, 5000.0), new Vec3d(0.0, -300.0, 0.0),
            FrameRotation.BodyToWorld(Math.PI, 0.0, 0.0), default, 0.0);
        EntityHandle missileA = world.SpawnOrdnance(assets, "missile.simdef", "air.simdef", in misAInit, faction: 2);
        Vec3d posB = new(1500.0, 2500.0, 5000.0);
        Vec3d velB = ScaleVec(UnitVec(SubVec(new Vec3d(0.0, 0.0, 5000.0), posB)), 300.0);
        double yawB = Math.Atan2(velB.X, velB.Y);
        Assert.InRange(yawB, -2.61, -2.59);
        var misBInit = new OrdnanceState(posB, velB, FrameRotation.BodyToWorld(yawB, 0.0, 0.0), default, 0.0);
        EntityHandle missileB = world.SpawnOrdnance(assets, "missile.simdef", "air.simdef", in misBInit, faction: 2);
        PlayerInput input = new() { ThrottleLin = 0.85 };
        var mawsSensorOffset = new Vec3d(0.0, 0.0, -0.5);

        uint tokenA = 0, tokenB = 0;
        int bothConfirmedTicks = 0;
        int firstEngagedTick = -1;
        uint activeTokenAtEngage = 0;
        bool bothLockedAt29 = false;
        bool bothUndazzledAt29 = false;
        int aDazzledOrLostTicks = 0;
        int bNotLockedTicks = 0;
        double maxBJamIrradiance = 0.0;
        double maxBeamDotA = 0.0;
        double minBeamDotB = 1.0;
        double aWonCueAz = double.NaN;
        for (int tick = 1; tick <= 80; tick++)
        {
            SimWorld.AdvanceSteps(ref world, in input, 1, 0.01);
            Assert.True(world.TryGetMawsState(air, out MawsState maws, out MawsDiagnostics mawsDiag));
            Assert.True(world.TryGetDircmState(air, out DircmState dircm));
            Assert.True(world.TryGetDircmBeam(air, out DircmBeam beam));
            Assert.True(world.TryGetDircmDiagnostics(air, out DircmDiagnostics dircmDiag));
            Assert.True(world.TryGetIrSeekerState(missileA, out IrSeekerState seekerA, out IrSeekerDiagnostics seekerADiag));
            Assert.True(world.TryGetIrSeekerState(missileB, out IrSeekerState seekerB, out IrSeekerDiagnostics seekerBDiag));
            Assert.True(world.TryGetAirframeState(air, out FlightState fs, out _));
            Assert.True(world.TryGetOrdnanceState(missileA, out OrdnanceState ordA, out _));
            Assert.True(world.TryGetOrdnanceState(missileB, out OrdnanceState ordB, out _));
            Vec3d mawsSensorPos = AddVec(fs.PositionM, FrameRotation.Rotate(fs.BodyToWorld, mawsSensorOffset));
            Vec3d dirToA = UnitVec(SubVec(ordA.PositionM, mawsSensorPos));
            Vec3d dirToB = UnitVec(SubVec(ordB.PositionM, mawsSensorPos));
            int slotA = -1, slotB = -1;
            for (int s = 0; s < mSpec.MaxThreatSlots; s++)
            {
                if (!maws.Slots[s].Active || !maws.Slots[s].Confirmed)
                {
                    continue;
                }

                if (DotProduct(maws.Slots[s].LosDirWorld, dirToA) > 0.999)
                {
                    slotA = s;
                }

                if (DotProduct(maws.Slots[s].LosDirWorld, dirToB) > 0.999)
                {
                    slotB = s;
                }
            }

            if (tick == 29)
            {
                bothLockedAt29 = seekerA.Phase == IrSeekerPhase.Locked && seekerB.Phase == IrSeekerPhase.Locked;
                bothUndazzledAt29 = !seekerADiag.Dazzled && !seekerBDiag.Dazzled && !dircm.Engaged;
                Assert.Equal(0, mawsDiag.ConfirmedCount);
            }

            if (slotA >= 0 && slotB >= 0)
            {
                bothConfirmedTicks++;
                Assert.NotEqual(slotA, slotB);
                tokenA = maws.Slots[slotA].CueToken;
                tokenB = maws.Slots[slotB].CueToken;
                Assert.Equal(2, mawsDiag.ConfirmedCount);
                Assert.Equal(1u, tokenA); // first spawned / first confirmed threat gets token 1
                Assert.Equal(2u, tokenB);
                Assert.True(maws.Slots[slotA].Active && maws.Slots[slotA].Confirmed);
                Assert.True(maws.Slots[slotB].Active && maws.Slots[slotB].Confirmed);
                // The turret is engaged on token A and never on token B while both are confirmed.
                Assert.True(dircm.Engaged);
                Assert.Equal(tokenA, dircm.ActiveCueToken);
                AssertVecNear(maws.Slots[slotA].LosDirWorld, dircm.CueDirectionWorld, 1e-12);
                Assert.True(DotProduct(dircm.CueDirectionWorld, maws.Slots[slotB].LosDirWorld) < 0.9,
                    "The stored cue must point at the token-A missile, not the token-B missile.");
            }

            if (tick >= 30)
            {
                Assert.True(dircm.Engaged, $"tick {tick}: DIRCM should stay engaged on the first threat while both are confirmed.");
                Assert.Equal(tokenA, dircm.ActiveCueToken);
                Assert.True(dircmDiag.InFieldOfRegard);
                Assert.True(dircmDiag.CueAccepted || dircmDiag.Engaged);
                if (firstEngagedTick < 0)
                {
                    firstEngagedTick = tick;
                    activeTokenAtEngage = dircm.ActiveCueToken;
                    aWonCueAz = dircmDiag.CueAzimuthRad;
                }

                // Throttle-independent proof of aim: the beam tracks missile A's actual bearing
                // and stays far away from missile B's bearing throughout the engagement.
                Assert.True(world.TryGetDircmBeam(air, out DircmBeam beamNow));
                Vec3d turretPos = AddVec(fs.PositionM, FrameRotation.Rotate(fs.BodyToWorld, new Vec3d(0.0, 0.5, -0.5)));
                Vec3d beamDir = beamNow.DirectionWorld;
                maxBeamDotA = Math.Max(maxBeamDotA, DotProduct(beamDir, UnitVec(SubVec(ordA.PositionM, turretPos))));
                minBeamDotB = Math.Min(minBeamDotB, DotProduct(beamDir, UnitVec(SubVec(ordB.PositionM, turretPos))));

                if (seekerADiag.Dazzled)
                {
                    Assert.Equal(IrSeekerPhase.Lost, seekerA.Phase);
                    aDazzledOrLostTicks++;
                }

                maxBJamIrradiance = Math.Max(maxBJamIrradiance, seekerBDiag.JamIrradianceWm2);
                Assert.False(seekerBDiag.Dazzled, $"tick {tick}: the unengaged second missile must not be dazzled by the token-A beam.");
                if (seekerB.Phase != IrSeekerPhase.Locked)
                {
                    bNotLockedTicks++;
                }
            }
        }

        Assert.True(bothLockedAt29, "Both Gen-2 seekers must hold lock before the first MAWS/DIRCM tick.");
        Assert.True(bothUndazzledAt29);
        Assert.Equal(51, bothConfirmedTicks); // both threats confirmed together on ticks 30..80
        Assert.Equal(30, firstEngagedTick);
        Assert.Equal(1u, activeTokenAtEngage);
        Assert.Equal(1u, tokenA);
        Assert.Equal(2u, tokenB);
        Assert.True(aWonCueAz > -0.02 && aWonCueAz < 0.02, $"Token-A cue azimuth should be near boresight, got {aWonCueAz:F5}.");
        Assert.Equal(51, aDazzledOrLostTicks);
        Assert.Equal(0, bNotLockedTicks);
        Assert.Equal(0.0, maxBJamIrradiance);
        Assert.True(maxBeamDotA > 0.999, $"Beam must aim at the engaged missile A; best dot {maxBeamDotA:F6}.");
        Assert.True(minBeamDotB < 0.9, $"Beam must stay well off the unengaged missile B; min dot {minBeamDotB:F6} (0.9 ~ 25.8 deg).");
        Assert.True(world.TryGetDircmState(air, out DircmState finalDircm));
        Assert.True(finalDircm.Engaged);
        Assert.Equal(1u, finalDircm.ActiveCueToken);
        Assert.True(world.TryGetDircmBeam(air, out DircmBeam finalBeam));
        Assert.True(finalBeam.Emitting && finalBeam.Valid);
        Assert.True(world.TryGetIrSeekerState(missileA, out IrSeekerState finalA, out IrSeekerDiagnostics finalADiag));
        Assert.True(world.TryGetIrSeekerState(missileB, out IrSeekerState finalB, out IrSeekerDiagnostics finalBDiag));
        Assert.Equal(IrSeekerPhase.Lost, finalA.Phase);
        Assert.True(finalADiag.Dazzled);
        Assert.Equal(IrSeekerPhase.Locked, finalB.Phase);
        Assert.False(finalBDiag.Dazzled);
        Assert.Equal(0.0, finalBDiag.JamIrradianceWm2);
        Console.WriteLine($"PHASE4D1_GATES DIRCM_TOKEN_ARBITRATION bothConfirmedTicks={bothConfirmedTicks} mawsTokens=({tokenA},{tokenB}) engageTick={firstEngagedTick} activeCueToken={finalDircm.ActiveCueToken} cueAzA={aWonCueAz:F5} beamDotA={maxBeamDotA:F6} beamDotBmin={minBeamDotB:F4} A=Lost/Dazzled B=Locked/undazzled jamB={maxBJamIrradiance:E1} aDazzledTicks={aDazzledOrLostTicks} bNotLockedTicks={bNotLockedTicks}");
    }

    [Fact]
    public void SimWorldDircmBodyFrameForRejectsAftCueWhileFullAzimuthMountDazzles()
    {
        // A single Gen-2 IR-seeker missile attacks from directly BEHIND the airframe (South).
        // The full-azimuth UV-C MAWS confirms it (bearing az ~ +-pi in the mount frame) and cues
        // the DIRCM. With the default +-2.5 rad (+-143 deg) turret azimuth FOR the aft cue lies
        // outside the turret's own body-frame limits: it still engages and slews, but clamps at
        // the FOR edge and cannot illuminate the missile, which stays Locked and undazzled.
        // Widening ONLY the mount azimuth FOR to +-pi lets the identical shot dazzle it.
        SimDefSet BuildForAssets(double azMin, double azMax) => BuildAssets(
            ("airframe.simdef", AirframeMawsDircmLaserYaml(afterburner: true, azimuthMinRad: azMin, azimuthMaxRad: azMax)),
            ("maws_uvc.simdef", MawsUvcYaml(framePeriodS: 0.3)),
            ("dircm.simdef", DircmYaml(fineCamera: false, azimuthMinRad: azMin, azimuthMaxRad: azMax)),
            ("missile.simdef", IrSeekerMissileYaml("gen2_rosette", burnTimeS: 2.5)));
        (SimWorld World, EntityHandle Air, EntityHandle Missile) Spawn(SimDefSet assets)
        {
            SimWorld w = SimWorld.CreateMultiBody(0.01, 17UL, 8, 64, assets.ConfigSetHash);
            var airInit = new FlightState(new Vec3d(0.0, 0.0, 5000.0), default, LevelNorth, default);
            EntityHandle air = w.SpawnAirframe(assets, "airframe.simdef", "air.simdef", null, in airInit, faction: 1);
            w.SetAirframeInput(air, new PlayerInput { ThrottleLin = 0.85 });
            var misInit = new OrdnanceState(new Vec3d(0.0, -3000.0, 5000.0), new Vec3d(0.0, 300.0, 0.0), LevelNorth, default, 0.0);
            EntityHandle missile = w.SpawnOrdnance(assets, "missile.simdef", "air.simdef", in misInit, faction: 2);
            return (w, air, missile);
        }

        PlayerInput input = new() { ThrottleLin = 0.85 };

        // ---- Case 1: default narrow FOR [-2.5, +2.5] rad (pack authors +-2.5 on the mount).
        SimDefSet narrowAssets = BuildForAssets(-2.5, 2.5);
        Assert.Equal(-2.5, narrowAssets.Dircms["dircm.simdef"].AzimuthMinRad);
        Assert.Equal(2.5, narrowAssets.Dircms["dircm.simdef"].AzimuthMaxRad);
        (SimWorld narrowWorld, EntityHandle nAir, EntityHandle nMissile) = Spawn(narrowAssets);
        bool nLockedAt29 = false, nUndazzledAt29 = false;
        bool nEngagedEveryTick = true;
        bool nInForEver = false;
        bool nEverDazzled = false;
        bool nEverValidBeam = false;
        bool nLostAfterEngage = false;
        int nFirstEngagedTick = -1;
        int nFirstTurretAtLimitTick = -1;
        double nFinalCueAz = 0, nFinalDesiredAz = 0, nFinalTurretAz = 0, nFinalCueEl = 0, nFinalTurretEl = 0;
        for (int tick = 1; tick <= 80; tick++)
        {
            SimWorld.AdvanceSteps(ref narrowWorld, in input, 1, 0.01);
            Assert.True(narrowWorld.TryGetMawsState(nAir, out MawsState nMaws, out MawsDiagnostics nMawsDiag));
            Assert.True(narrowWorld.TryGetDircmState(nAir, out DircmState nDircm));
            Assert.True(narrowWorld.TryGetDircmBeam(nAir, out DircmBeam nBeam));
            Assert.True(narrowWorld.TryGetDircmDiagnostics(nAir, out DircmDiagnostics nDiag));
            Assert.True(narrowWorld.TryGetIrSeekerState(nMissile, out IrSeekerState nSeeker, out IrSeekerDiagnostics nSeekerDiag));
            if (tick == 29)
            {
                nLockedAt29 = nSeeker.Phase == IrSeekerPhase.Locked;
                nUndazzledAt29 = !nSeekerDiag.Dazzled && !nDircm.Engaged;
            }

            if (tick >= 30)
            {
                if (nFirstEngagedTick < 0 && nDircm.Engaged)
                {
                    nFirstEngagedTick = tick;
                }

                nEngagedEveryTick &= nDircm.Engaged;
                nInForEver |= nDiag.InFieldOfRegard;
                nEverDazzled |= nSeekerDiag.Dazzled;
                nEverValidBeam |= nBeam.Valid;
                Assert.True(!nDiag.CueAccepted || nBeam.Emitting, $"tick {tick}: cue accepted but beam not emitting.");

                if (nFirstTurretAtLimitTick < 0 && Math.Abs(nDiag.TurretAzimuthRad) >= 2.5 - 1e-9)
                {
                    nFirstTurretAtLimitTick = tick;
                }

                if (tick >= 45 && nSeeker.Phase != IrSeekerPhase.Locked)
                {
                    nLostAfterEngage = true;
                }
            }

            if (tick == 80)
            {
                nFinalCueAz = nDiag.CueAzimuthRad;
                nFinalDesiredAz = nDiag.DesiredAzimuthRad;
                nFinalTurretAz = nDiag.TurretAzimuthRad;
                nFinalCueEl = nDiag.CueElevationRad;
                nFinalTurretEl = nDiag.TurretElevationRad;
            }
        }

        Assert.True(nFirstEngagedTick == 30, $"Narrow-FOR DIRCM should still engage on the first MAWS frame, got tick {nFirstEngagedTick}.");
        Assert.True(nEngagedEveryTick, "The out-of-FOR cue stays accepted (engaged) while the turret is clamped at its FOR edge.");
        Assert.True(nLockedAt29 && nUndazzledAt29, "Behind missile must be locked and undazzled before the MAWS frame.");
        Assert.False(nInForEver, "An aft cue at az ~ +-pi must never be inside the +-2.5 rad turret FOR.");
        Assert.InRange(Math.Abs(nFinalCueAz), Math.PI - 1e-3, Math.PI + 1e-3);
        Assert.InRange(nFinalCueEl, -0.01, 0.01);
        double nExpectedClamp = nFinalCueAz >= 0.0 ? 2.5 : -2.5;
        Assert.Equal(nExpectedClamp, nFinalDesiredAz, 9);
        Assert.Equal(nExpectedClamp, nFinalTurretAz, 9);
        Assert.InRange(nFinalTurretEl, -0.01, 0.01);
        Assert.False(nEverValidBeam, "A beam aiming outside the turret FOR must not be valid.");
        Assert.False(nEverDazzled, "The missile outside the turret FOR must never be dazzled.");
        Assert.False(nLostAfterEngage, "The missile outside the turret FOR must stay Locked.");
        Assert.True(narrowWorld.TryGetDircmState(nAir, out DircmState nFinalDircm));
        Assert.True(nFinalDircm.Engaged);
        Assert.Equal(1u, nFinalDircm.ActiveCueToken);
        Assert.True(narrowWorld.TryGetDircmBeam(nAir, out DircmBeam nFinalBeam));
        Assert.True(nFinalBeam.Emitting);
        Assert.False(nFinalBeam.Valid);
        Assert.True(narrowWorld.TryGetIrSeekerState(nMissile, out IrSeekerState nFinalSeeker, out IrSeekerDiagnostics nFinalDiag));
        Assert.Equal(IrSeekerPhase.Locked, nFinalSeeker.Phase);
        Assert.False(nFinalDiag.Dazzled);
        Assert.Equal(0.0, nFinalDiag.JamIrradianceWm2);
        Assert.InRange(nFirstTurretAtLimitTick, 40, 44);
        // ---- Case 2: full-azimuth mount FOR [-pi, +pi] rad with the same geometry and shot.
        SimDefSet wideAssets = BuildForAssets(-Math.PI, Math.PI);
        Assert.Equal(-Math.PI, wideAssets.Dircms["dircm.simdef"].AzimuthMinRad);
        Assert.Equal(Math.PI, wideAssets.Dircms["dircm.simdef"].AzimuthMaxRad);
        (SimWorld wideWorld, EntityHandle wAir, EntityHandle wMissile) = Spawn(wideAssets);
        bool wLockedAt29 = false;
        int wFirstEngagedTick = -1;
        int wFirstInForTick = -1;
        int wFirstValidBeamTick = -1;
        int wFirstDazzledTick = -1;
        double wFinalCueAz = 0, wFinalDesiredAz = 0, wFinalTurretAz = 0, wFinalTurretEl = 0;
        for (int tick = 1; tick <= 90; tick++)
        {
            SimWorld.AdvanceSteps(ref wideWorld, in input, 1, 0.01);
            Assert.True(wideWorld.TryGetDircmState(wAir, out DircmState wDircm));
            Assert.True(wideWorld.TryGetDircmBeam(wAir, out DircmBeam wBeam));
            Assert.True(wideWorld.TryGetDircmDiagnostics(wAir, out DircmDiagnostics wDiag));
            Assert.True(wideWorld.TryGetIrSeekerState(wMissile, out IrSeekerState wSeeker, out IrSeekerDiagnostics wSeekerDiag));
            if (tick == 29)
            {
                wLockedAt29 = wSeeker.Phase == IrSeekerPhase.Locked;
            }

            if (tick >= 30)
            {
                if (wDircm.Engaged && wFirstEngagedTick < 0)
                {
                    wFirstEngagedTick = tick;
                }

                if (wDiag.InFieldOfRegard && wFirstInForTick < 0)
                {
                    wFirstInForTick = tick;
                }

                if (wBeam.Valid && wFirstValidBeamTick < 0)
                {
                    wFirstValidBeamTick = tick;
                }

                if (wSeekerDiag.Dazzled && wFirstDazzledTick < 0)
                {
                    wFirstDazzledTick = tick;
                }
            }

            if (tick == 90)
            {
                wFinalCueAz = wDiag.CueAzimuthRad;
                wFinalDesiredAz = wDiag.DesiredAzimuthRad;
                wFinalTurretAz = wDiag.TurretAzimuthRad;
                wFinalTurretEl = wDiag.TurretElevationRad;
            }
        }

        Assert.True(wLockedAt29, "Behind missile must be Locked before the MAWS cue in the wide-FOR control too.");
        Assert.Equal(30, wFirstEngagedTick);
        Assert.Equal(30, wFirstInForTick);
        Assert.InRange(Math.Abs(wFinalCueAz), Math.PI - 1e-3, Math.PI + 1e-3);
        // With the +-pi bounds the aft cue (az ~ +-pi, a few 1e-5 rad off the exact axis because
        // of the turret/MAWS lateral offsets) is inside the FOR, so the desired azimuth is the
        // unclamped cue azimuth and the turret slews all the way onto it.
        Assert.Equal(wFinalCueAz, wFinalDesiredAz, 9);
        Assert.Equal(wFinalCueAz, wFinalTurretAz, 9);
        Assert.InRange(wFinalTurretEl, -0.01, 0.01);
        // 20 rad/s slew from the 0 rad park to +-pi takes ~16 ticks (0.16 s) after engagement.
        Assert.InRange(wFirstValidBeamTick, 44, 48);
        Assert.True(wFirstDazzledTick >= wFirstValidBeamTick && wFirstDazzledTick <= wFirstValidBeamTick + 2,
            $"Seeker should be dazzled as soon as the beam becomes valid on target: validTick={wFirstValidBeamTick}, dazzledTick={wFirstDazzledTick}.");
        Assert.True(wideWorld.TryGetDircmDiagnostics(wAir, out DircmDiagnostics wFinalDiag));
        Assert.True(wFinalDiag.InFieldOfRegard);
        Assert.True(wideWorld.TryGetDircmBeam(wAir, out DircmBeam wFinalBeam));
        Assert.True(wFinalBeam.Emitting && wFinalBeam.Valid);
        Assert.True(wideWorld.TryGetIrSeekerState(wMissile, out IrSeekerState wFinalSeeker, out IrSeekerDiagnostics wFinalSeekerDiag));
        Assert.Equal(IrSeekerPhase.Lost, wFinalSeeker.Phase);
        Assert.True(wFinalSeekerDiag.Dazzled);
        Assert.True(wFinalSeekerDiag.JamIrradianceWm2 >= wideAssets.Ordnances["missile.simdef"].IrSeeker!.LaserDazzleThresholdWm2);
        Console.WriteLine($"PHASE4D1_GATES DIRCM_BODY_FOR narrow: engageTick={nFirstEngagedTick} engagedEveryTick={nEngagedEveryTick} inForEver={nInForEver} cueAz={nFinalCueAz:F5} desiredAz={nFinalDesiredAz:F2} turretAz={nFinalTurretAz:F2} clampedAtTick={nFirstTurretAtLimitTick} beamEmitting={nFinalBeam.Emitting} beamValid={nFinalBeam.Valid} seekerPhase={nFinalSeeker.Phase} dazzled={nFinalDiag.Dazzled} jam={nFinalDiag.JamIrradianceWm2:E1}; fullAzControl: inForTick={wFirstInForTick} desiredAz={wFinalDesiredAz:F4} turretAz={wFinalTurretAz:F4} validBeamTick={wFirstValidBeamTick} dazzledTick={wFirstDazzledTick} seekerPhase={wFinalSeeker.Phase} dazzled={wFinalSeekerDiag.Dazzled}");
    }

    private static string MawsUvcYaml(double framePeriodS = 0.3) =>
        $"role: maws\nkind: uvc_solar_blind\nframe_period_s: {framePeriodS.ToString(System.Globalization.CultureInfo.InvariantCulture)}\ndrop_timeout_s: 0.6\ndetection_threshold_wm2: 1e-10\nelevation_min_rad: -0.7853981633974483\nelevation_max_rad: 0.7853981633974483\n";

    private static string DircmYaml(bool fineCamera, double azimuthMinRad = -2.5, double azimuthMaxRad = 2.5)
    {
        string core = "role: dircm\nkind: laser\nemission_bands: [mwir_cont]\npower_w: 2000.0\njitter_sigma_rad: 0.0\ndivergence_rad: 0.002\nmax_slew_rate_radps: 20.0\nelevation_min_rad: -1.2\nelevation_max_rad: 1.2\n"
            + "azimuth_min_rad: " + azimuthMinRad.ToString("R", System.Globalization.CultureInfo.InvariantCulture) + "\n"
            + "azimuth_max_rad: " + azimuthMaxRad.ToString("R", System.Globalization.CultureInfo.InvariantCulture) + "\n";
        return fineCamera
            ? core + "has_fine_track_camera: true\nfine_track_fov_rad: 0.12\nfine_track_max_range_m: 8000.0\nfine_track_min_irradiance_wm2: 1e-12\n"
            : core;
    }

    /// <summary>Afterburner-lit airframe with a UV-C MAWS at [0,0,-0.5] and a forward-mounted DIRCM laser at [0,0.5,-0.5].</summary>
    private static string AirframeMawsDircmLaserYaml(bool afterburner = true, double azimuthMinRad = -2.5, double azimuthMaxRad = 2.5) => BaseAirframeYaml() + "\n" + $"""
        thermal_source:
          profile: default_aircraft
          afterburner_on: {(afterburner ? "true" : "false")}
        sensor_mounts:
          - kind: maws
            asset: maws_uvc.simdef
            offset_body_m: [0.0, 0.0, -0.5]
          - kind: dircm
            asset: dircm.simdef
            offset_body_m: [0.0, 0.5, -0.5]
        """;

    /// <summary>Counterfactual airframe: afterburner-lit with the same DIRCM mount but NO MAWS (no cue source).</summary>
    private static string AirframeDircmOnlyLaserYaml() => BaseAirframeYaml() + "\n" + """
        thermal_source:
          profile: default_aircraft
          afterburner_on: true
        sensor_mounts:
          - kind: dircm
            asset: dircm.simdef
            offset_body_m: [0.0, 0.5, -0.5]
        """;

    /// <summary>Motorized analog-rate-loop IR-seeker missile (gen2_rosette by default) used as a physical DIRCM victim.</summary>
    private static string IrSeekerMissileYaml(string kind = "gen2_rosette", double burnTimeS = 2.0) => $$"""
        role: ordnance
        launch_mass_kg: 85.0
        inertia_kgm2: [0.25, 42.0]
        reference:
          area_m2: 0.0127
          length_m: 2.87
        aero:
          cx_k_lin: 1.0
          dist_from_cm_to_stab_m: 0.25
          wdk_lin: [0.1, 0.2, 0.2]
          drag_curve:
            - [0.0, 0.25]
            - [0.8, 0.28]
            - [1.2, 0.65]
            - [3.0, 0.42]
        motor:
          stages:
            - delay_s: 0.0
              burn_time_s: {{burnTimeS.ToString(System.Globalization.CultureInfo.InvariantCulture)}}
              propellant_mass_kg: 25.0
              sea_level_thrust_n: 3000.0
              vacuum_thrust_n: 3500.0
        guidance:
          midcourse_hz: 0.0
          terminal_hz: 0.0
          pn_gain: 4.0
          apn_gain: 2.0
          cn_alpha_per_rad: 24.0
          cn_max: 10.0
          induced_drag_k: 0.03
          fin_cn_per_rad: 6.0
          fin_arm_m: 1.1
          fin_max_rad: 0.35
          fin_rate_radps: 8.0
          tvc_max_rad: 0.2
          tvc_rate_radps: 8.0
          tvc_arm_m: 1.3
          max_accel_mps2: 400.0
          max_aoa_rad: 0.45
          max_rate_radps: 6.0
          handoff_cone_rad: 1.0471975511965976
          rate_kp: 12.0
          aoa_kp: 5.0
          guidance_computer: analog_rate_loop
          closing_speed_source: nominal_constant
          nominal_closing_speed_mps: 800.0
          nav_sensors: [roll_rate_damper]
        ir_seeker:
          kind: {{kind}}
        thermal_source:
          profile: default_rocket_motor
          length_m: 3.0
          fuselage_radius_m: 0.09
        """;

    private const string RwrYaml = """
        role: rwr
        receiver:
          role: one_way_intercept
          passband: x
          coherence: non_coherent
          angle_tracker: monopulse
          steering: esa
          polarization: horizontal
          center_frequency_hz: 10000000000.0
          bandwidth_hz: 1000000000.0
          noise_figure_lin: 3.0
          min_detectable_signal_w: 1e-11
          system_loss_lin: 1.2
          antenna:
            mainlobe_gain_lin: 4.0
            sidelobe_gain_lin: 1.0
            half_beamwidth_rad: 3.141592653589793
        """;

    private static string AirframeMawsDircmYaml(bool fineCamera) => BaseAirframeYaml() + "\n" + """
        thermal_source:
          profile: default_aircraft
        sensor_mounts:
          - kind: maws
            asset: maws_uvc.simdef
            offset_body_m: [0.0, 0.0, -0.5]
          - kind: dircm
            asset: dircm.simdef
            offset_body_m: [0.0, 0.5, -0.5]
        """;

    private static string RichAirframeYaml(string mawsAsset) => BaseAirframeYaml() + "\n" + $"""
        thermal_source:
          profile: default_aircraft
        sensor_mounts:
          - kind: irst
            asset: irst.simdef
            offset_body_m: [2.0, 0.0, 0.0]
          - kind: maws
            asset: {mawsAsset}
            offset_body_m: [0.0, 0.0, -0.5]
          - kind: lwr
            asset: lwr.simdef
            offset_body_m: [-2.0, 0.0, 0.0]
          - kind: dircm
            asset: dircm.simdef
            offset_body_m: [0.0, 0.5, -0.5]
        """;

    private static string BaseAirframeYaml() => """
        role: airframe
        meta: { schema_version: 1, status: draft, sources: [], estimates: ["Synthetic airframe for Phase 4D-1 world tests."] }
        mass_kg: 1200
        inertia: { x_kg_m2: 1800, y_kg_m2: 2400, z_kg_m2: 3600 }
        maximum_thrust_n: 2400
        thrust_lag_s: 0.4
        thrust_table:
          mach: [0, 0.5, 1]
          rows:
            - { altitude_m: 0, multiplier_lin: [1.0, 0.6, 0.3] }
            - { altitude_m: 10000, multiplier_lin: [0.8, 0.5, 0.2] }
        aerodynamics:
          reference: { area_m2: 16, span_m: 10, chord_m: 1.6 }
          moment_reference: { x_m: 0, y_m: 0, z_m: 0 }
          surface_limits: { roll_deg: 20, pitch_deg: 25, yaw_deg: 25 }
          alpha_range: { minimum_deg: -10, maximum_deg: 20 }
          beta_range: { minimum_deg: -20, maximum_deg: 20 }
          terms:
            - { coefficient: cx, values: [-0.03] }
            - { coefficient: cy, values: [0] }
            - { coefficient: cz, values: [-0.3] }
            - { coefficient: cl, values: [0] }
            - { coefficient: cm, values: [0] }
            - { coefficient: cn, values: [0] }
        control:
          mode: fbw
          actuators: { pitch_slew_rad_per_s: 1, roll_slew_rad_per_s: 2, yaw_slew_rad_per_s: 0.5 }
          damping: { pitch_s: 0.5, roll_s: 0.4, yaw_s: 0.6 }
          gain_schedule:
            - { dynamic_pressure_pa: 1000, gain_multiplier_lin: 1 }
            - { dynamic_pressure_pa: 5000, gain_multiplier_lin: 0.5 }
          load_factor: { maximum_lin: 4, minimum_lin: -1, knee_lin: 0.5, proportional_lin: 0.1, integral_per_s: 0.8 }
          angle_of_attack: { maximum_deg: 8, minimum_deg: -6, knee_lin: 0.2, gain_per_rad: 8 }
        landing_gear:
          nose: { x_m: 2, y_m: 0, z_m: 1 }
          right_main: { x_m: -1, y_m: 1, z_m: 1 }
          spring_n_per_m: 40000
          damping_ns_per_m: 3000
          mu_lin: 0.6
          slip_mps: 1
          area_m2: 10
          delta_cd0_lin: 0.02
        """;

    private static string UnguidedMissileYaml(double burnTimeS) => $$"""
        role: ordnance
        launch_mass_kg: 85.0
        inertia_kgm2: [0.25, 42.0]
        reference:
          area_m2: 0.0127
          length_m: 2.87
        aero:
          cx_k_lin: 1.0
          dist_from_cm_to_stab_m: 0.25
          wdk_lin: [0.1, 0.2, 0.2]
          drag_curve:
            - [0.0, 0.25]
            - [0.8, 0.28]
            - [1.2, 0.65]
            - [3.0, 0.42]
        motor:
          stages:
            - delay_s: 0.0
              burn_time_s: {{burnTimeS.ToString(System.Globalization.CultureInfo.InvariantCulture)}}
              propellant_mass_kg: 25.0
              sea_level_thrust_n: 3000.0
              vacuum_thrust_n: 3500.0
        thermal_source:
          profile: default_rocket_motor
          length_m: 3.0
          fuselage_radius_m: 0.09
        """;

    private static string DigitalHybridMissileYaml(double nominalClosingSpeedMps = 0.0) => $$"""
        role: ordnance
        launch_mass_kg: 85.0
        inertia_kgm2: [0.25, 42.0]
        reference:
          area_m2: 0.0127
          length_m: 2.87
        aero:
          cx_k_lin: 1.0
          dist_from_cm_to_stab_m: 0.25
          wdk_lin: [0.1, 0.2, 0.2]
          drag_curve:
            - [0.0, 0.25]
            - [0.8, 0.28]
            - [1.2, 0.65]
            - [3.0, 0.42]
        motor:
          stages:
            - delay_s: 0.0
              burn_time_s: 2.0
              propellant_mass_kg: 25.0
              sea_level_thrust_n: 3000.0
              vacuum_thrust_n: 3500.0
        guidance:
          midcourse_hz: 25.0
          terminal_hz: 80.0
          pn_gain: 4.0
          apn_gain: 2.0
          cn_alpha_per_rad: 24.0
          cn_max: 10.0
          induced_drag_k: 0.03
          fin_cn_per_rad: 6.0
          fin_arm_m: 1.1
          fin_max_rad: 0.35
          fin_rate_radps: 8.0
          tvc_max_rad: 0.2
          tvc_rate_radps: 8.0
          tvc_arm_m: 1.3
          max_accel_mps2: 400.0
          max_aoa_rad: 0.45
          max_rate_radps: 6.0
          handoff_cone_rad: 1.0471975511965976
          rate_kp: 12.0
          aoa_kp: 5.0
          guidance_computer: digital_hybrid_gnc
          nominal_closing_speed_mps: {{nominalClosingSpeedMps.ToString(System.Globalization.CultureInfo.InvariantCulture)}}
          nav_sensors: [imu_ins, gnss]
        thermal_source:
          profile: default_rocket_motor
          length_m: 3.0
          fuselage_radius_m: 0.09
        """;

    private static void AssertFiniteOrdnanceState(in OrdnanceState s)
    {
        Assert.True(double.IsFinite(s.PositionM.X) && double.IsFinite(s.PositionM.Y) && double.IsFinite(s.PositionM.Z), "Non-finite ordnance position.");
        Assert.True(double.IsFinite(s.VelocityMps.X) && double.IsFinite(s.VelocityMps.Y) && double.IsFinite(s.VelocityMps.Z), "Non-finite ordnance velocity.");
        Assert.True(double.IsFinite(s.BodyRatesRadps.X) && double.IsFinite(s.BodyRatesRadps.Y) && double.IsFinite(s.BodyRatesRadps.Z), "Non-finite ordnance body rates.");
        Assert.True(double.IsFinite(s.BodyToWorld.X) && double.IsFinite(s.BodyToWorld.Y) && double.IsFinite(s.BodyToWorld.Z) && double.IsFinite(s.BodyToWorld.W), "Non-finite ordnance attitude.");
        Assert.True(double.IsFinite(s.FlightTimeS), "Non-finite ordnance flight time.");
    }

    /// <summary>World direction of an emitter at sensor-frame FRD azimuth/elevation (radians, positive az right, positive el up).</summary>
    private static Vec3d RotateSensorDir(Quatd sensorToWorld, double azRad, double elRad, double rangeM = 1.0)
    {
        double cosEl = Math.Cos(elRad);
        var bodyDir = new Vec3d(cosEl * Math.Cos(azRad), cosEl * Math.Sin(azRad), -Math.Sin(elRad));
        Vec3d world = FrameRotation.Rotate(sensorToWorld, bodyDir);
        return new Vec3d(world.X * rangeM, world.Y * rangeM, world.Z * rangeM);
    }

    private static Quatd ComposeMountToWorld(Quatd platformBodyToWorld, double mountYaw, double mountPitch, double mountRoll) =>
        FrameRotation.Multiply(platformBodyToWorld, FrameRotation.BodyToWorld(mountYaw, mountPitch, mountRoll));

    private static LaserEmission MakeLaserToward(Vec3d receiverPosM, Vec3d sourcePosM, SpectralBand band, double powerW, double divergenceRad, double prfHz)
    {
        Vec3d raw = new(receiverPosM.X - sourcePosM.X, receiverPosM.Y - sourcePosM.Y, receiverPosM.Z - sourcePosM.Z);
        double len = Norm(raw);
        return new LaserEmission
        {
            Emitting = true,
            OriginM = sourcePosM,
            DirectionWorld = new Vec3d(raw.X / len, raw.Y / len, raw.Z / len),
            Band = band,
            PeakPowerW = powerW,
            DivergenceRad = divergenceRad,
            PrfHz = prfHz,
        };
    }

    /// <summary>Expected LWR quadrant index for a sensor-frame FRD azimuth, mirroring the documented sector rule.</summary>
    private static int ExpectedLwrQuadrant(double azRad, int count)
    {
        double normalized = azRad < 0.0 ? azRad + (2.0 * Math.PI) : azRad;
        double sector = (2.0 * Math.PI) / count;
        int idx = (int)Math.Floor((normalized + (sector * 0.5)) / sector) % count;
        return Math.Clamp(idx, 0, count - 1);
    }

    /// <summary>Sensor-frame azimuth of an LWR quadrant centre (radians in (-pi, pi]).</summary>
    private static double ExpectedLwrQuadrantCenterAz(int quadrant, int count)
    {
        double sector = (2.0 * Math.PI) / count;
        double az = quadrant * sector;
        return az > Math.PI ? az - (2.0 * Math.PI) : az;
    }

    private static int PackSectionHeaderOffset(byte[] pack, ushort sectionId)
    {
        int offset = SimDef.HeaderSize;
        ushort count = BinaryPrimitives.ReadUInt16LittleEndian(pack.AsSpan(14, 2));
        for (int i = 0; i < count; i++)
        {
            ushort id = BinaryPrimitives.ReadUInt16LittleEndian(pack.AsSpan(offset, 2));
            uint length = BinaryPrimitives.ReadUInt32LittleEndian(pack.AsSpan(offset + 8, 4));
            if (id == sectionId)
            {
                return offset;
            }

            offset += SimDef.SectionHeaderSize + checked((int)length);
        }

        return -1;
    }

    private static int PackSectionPayloadOffset(byte[] pack, ushort sectionId)
    {
        int header = PackSectionHeaderOffset(pack, sectionId);
        return header < 0 ? -1 : header + SimDef.SectionHeaderSize;
    }

    private static ushort PackSectionVersion(byte[] pack, ushort sectionId)
    {
        int header = PackSectionHeaderOffset(pack, sectionId);
        Assert.True(header >= 0, $"Pack section {sectionId} not found.");
        return BinaryPrimitives.ReadUInt16LittleEndian(pack.AsSpan(header + 4, 2));
    }

    private static int PackSectionPayloadLength(byte[] pack, ushort sectionId)
    {
        int header = PackSectionHeaderOffset(pack, sectionId);
        Assert.True(header >= 0, $"Pack section {sectionId} not found.");
        return checked((int)BinaryPrimitives.ReadUInt32LittleEndian(pack.AsSpan(header + 8, 4)));
    }

    private static SimDefSet BuildAssets(params (string Key, string Yaml)[] packs)
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"skydwell_4d1_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string airYaml = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "air.yaml"));
            File.WriteAllText(Path.Combine(tempDir, "air.yaml"), airYaml);
            foreach ((string key, string yaml) in packs)
            {
                File.WriteAllText(Path.Combine(tempDir, key.Replace(".simdef", ".yaml", StringComparison.Ordinal)), yaml);
            }

            return ConfigBaker.VerifyDirectory(tempDir);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    private static double Norm(Vec3d v) => Math.Sqrt((v.X * v.X) + (v.Y * v.Y) + (v.Z * v.Z));
}
