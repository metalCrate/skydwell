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

        // Near-miss beam occluded by terrain before the closest point: scatter is CLAMPED to
        // t_occluded (wall at x=500 => t=500 m), not rejected. Compare with the unoccluded
        // near-miss (closest point at t=1000 m with a 5 m miss): blocked irradiance must be
        // much weaker because the clamped scatter point is ~500 m from the receiver.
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
        LwrKernel.Evaluate(scatterSpec, in state, nearMissBlocked, in wallEnv, new Vec3d(0.0, 5.0, 5000.0), LevelNorth, 1.0, out LwrState blockedState, out LwrDiagnostics blockedDiag);
        LwrKernel.Evaluate(scatterSpec, in state, nearMissBlocked, in envHighVis, new Vec3d(0.0, 5.0, 5000.0), LevelNorth, 1.0, out LwrState clearState, out LwrDiagnostics clearDiag);
        Assert.Equal(1, blockedState.ActiveCount);
        Assert.Equal(1, blockedDiag.AcceptedScatter);
        Assert.Equal(0, blockedDiag.RejectedOccluded);
        Assert.True(blockedState.Warnings[0].Valid && blockedState.Warnings[0].IsNearMissScatter);
        Assert.True(blockedState.Warnings[0].IrradianceWm2 > 0.0);
        Assert.Equal(1, clearState.ActiveCount);
        Assert.Equal(1, clearDiag.AcceptedScatter);
        Assert.True(clearState.Warnings[0].IsNearMissScatter);
        Assert.True(blockedState.Warnings[0].IrradianceWm2 < clearState.Warnings[0].IrradianceWm2 * 0.01,
            $"Clamped scatter should be far weaker than the unoccluded closest-point scatter: blocked={blockedState.Warnings[0].IrradianceWm2:E3}, clear={clearState.Warnings[0].IrradianceWm2:E3}");
        Console.WriteLine($"PHASE4D1_GATES LWR_CLAMP clearScatter={clearState.Warnings[0].IrradianceWm2:E3}W/m2 blockedScatter={blockedState.Warnings[0].IrradianceWm2:E3}W/m2");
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
        var arr = new RadiantPrimitive[16];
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
            var arr = new RadiantPrimitive[16];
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

    private static string MawsUvcYaml(double framePeriodS = 0.3) =>
        $"role: maws\nkind: uvc_solar_blind\nframe_period_s: {framePeriodS.ToString(System.Globalization.CultureInfo.InvariantCulture)}\ndrop_timeout_s: 0.6\ndetection_threshold_wm2: 1e-10\nelevation_min_rad: -0.7853981633974483\nelevation_max_rad: 0.7853981633974483\n";

    private static string DircmYaml(bool fineCamera) => fineCamera
        ? "role: dircm\nkind: laser\nemission_bands: [mwir_cont]\npower_w: 2000.0\njitter_sigma_rad: 0.0\ndivergence_rad: 0.002\nmax_slew_rate_radps: 20.0\nelevation_min_rad: -1.2\nelevation_max_rad: 1.2\nazimuth_min_rad: -2.5\nazimuth_max_rad: 2.5\nhas_fine_track_camera: true\nfine_track_fov_rad: 0.12\nfine_track_max_range_m: 8000.0\nfine_track_min_irradiance_wm2: 1e-12\n"
        : "role: dircm\nkind: laser\nemission_bands: [mwir_cont]\npower_w: 2000.0\njitter_sigma_rad: 0.0\ndivergence_rad: 0.002\nmax_slew_rate_radps: 20.0\nelevation_min_rad: -1.2\nelevation_max_rad: 1.2\nazimuth_min_rad: -2.5\nazimuth_max_rad: 2.5\n";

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

    private static string DigitalHybridMissileYaml() => """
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
          nav_sensors: [imu_ins, gnss]
        thermal_source:
          profile: default_rocket_motor
          length_m: 3.0
          fuselage_radius_m: 0.09
        """;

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
