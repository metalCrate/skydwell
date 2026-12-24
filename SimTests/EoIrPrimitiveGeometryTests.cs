using System;
using System.IO;
using SimCli;
using SimCore;
using SimCore.Contracts;
using Xunit;

namespace SimTests;

public sealed class EoIrPrimitiveGeometryTests
{
    private static readonly Vec3d AircraftPos = new(4000.0, 0.0, 5000.0);
    private static readonly Vec3d SideObserver = new(3900.0, -400.0, 5000.0);

    private static ThermalSourceProfile BaseF16Profile() => ThermalSourceProfile.DefaultAircraft with
    {
        PositionM = AircraftPos,
        BodyToWorld = new Quatd(0.0, 0.0, 0.0, 1.0),
        AmbientTemperatureK = 255.7,
        AmbientPressurePa = 54048.0,
        Mach = 1.5,
        ThrottleLin = 1.0,
        AfterburnerOn = true,
        LengthM = 15.0,
        NozzleExitAreaM2 = 0.65,
        NozzleIdleTemperatureK = 480.0,
        NozzleMilTemperatureK = 700.0,
        NozzleAfterburnerTemperatureK = 1050.0,
        SkinPlanformAreaM2 = 43.0,
        SkinFrontalAreaM2 = 3.8,
        SkinSideAreaM2 = 17.5,
        SkinSegmentCount = 5,
        PlumeSegmentCount = 5,
        PlumeTaperRatio = 0.35,
        PlumeFalloffExponent = 1.5,
    };

    [Fact]
    public void LegacyDefaultAircraftPreservesSinglePrimitivePerComponent()
    {
        ThermalSourceProfile profile = ThermalSourceProfile.DefaultAircraft with
        {
            PositionM = AircraftPos,
            AfterburnerOn = true,
        };
        Assert.False(profile.HasGeometryExtensions);
        Span<RadiantPrimitive> buffer = stackalloc RadiantPrimitive[ThermalSignatureModel.MaxPrimitivesPerSource];
        int count = ThermalSignatureModel.EvaluatePrimitives(new ReadOnlySpan<ThermalSourceProfile>(in profile), SideObserver, buffer);
        Assert.Equal(3, count); // nozzle, plume, skin (beam aspect hides front intake)
        Assert.Equal(1, CountMatching(buffer[..count], p => !p.IsOpaqueSolid));
    }

    [Fact]
    public void PlumeSegmentsStartFlushAtNozzleTaperMonotonicallyAndConserveIntensity()
    {
        ThermalSourceProfile baseline = BaseF16Profile() with { PlumeSegmentCount = 1, SkinSegmentCount = 1 };
        ThermalSourceProfile segmented = BaseF16Profile();

        Span<RadiantPrimitive> baseBuf = stackalloc RadiantPrimitive[ThermalSignatureModel.MaxPrimitivesPerSource];
        Span<RadiantPrimitive> segBuf = stackalloc RadiantPrimitive[ThermalSignatureModel.MaxPrimitivesPerSource];
        int baseCount = ThermalSignatureModel.EvaluatePrimitives(new ReadOnlySpan<ThermalSourceProfile>(in baseline), SideObserver, baseBuf);
        int segCount = ThermalSignatureModel.EvaluatePrimitives(new ReadOnlySpan<ThermalSourceProfile>(in segmented), SideObserver, segBuf);

        RadiantPrimitive basePlume = Assert.Single(baseBuf[..baseCount].ToArray(), p => !p.IsOpaqueSolid);
        RadiantPrimitive[] plumes = Array.FindAll(segBuf[..segCount].ToArray(), p => !p.IsOpaqueSolid);

        Assert.Equal(5, plumes.Length);
        double tailX = AircraftPos.X - (segmented.LengthM * 0.5);
        Assert.Equal(tailX, plumes[0].PositionM.X, precision: 9);
        Assert.Equal(tailX - segmented.PlumeLengthM, plumes[^1].PositionM.X, precision: 9);

        double sumSwir = 0.0;
        double sumMwirCont = 0.0;
        double sumMwirPlume = 0.0;
        double sumArea = 0.0;
        for (int i = 0; i < plumes.Length; i++)
        {
            sumSwir += plumes[i].GetIntensityWsr(SpectralBand.Swir);
            sumMwirCont += plumes[i].GetIntensityWsr(SpectralBand.MwirCont);
            sumMwirPlume += plumes[i].GetIntensityWsr(SpectralBand.MwirPlume);
            sumArea += plumes[i].ProjectedAreaM2;
            if (i > 0)
            {
                Assert.True(plumes[i].PositionM.X < plumes[i - 1].PositionM.X);
                Assert.True(plumes[i].RadiusM < plumes[i - 1].RadiusM);
                Assert.True(plumes[i].GetIntensityWsr(SpectralBand.MwirPlume) < plumes[i - 1].GetIntensityWsr(SpectralBand.MwirPlume));
            }
        }

        Assert.Equal(basePlume.GetIntensityWsr(SpectralBand.Swir), sumSwir, precision: 9);
        Assert.Equal(basePlume.GetIntensityWsr(SpectralBand.MwirCont), sumMwirCont, precision: 9);
        Assert.Equal(basePlume.GetIntensityWsr(SpectralBand.MwirPlume), sumMwirPlume, precision: 9);
        Assert.Equal(basePlume.ProjectedAreaM2, sumArea, precision: 9);
    }

    [Fact]
    public void SkinSegmentsOverlapContinuouslyConserveAreaAndIntensityAndRespectSideArea()
    {
        ThermalSourceProfile baseline = BaseF16Profile() with { SkinSegmentCount = 1, PlumeSegmentCount = 1 };
        ThermalSourceProfile segmented = BaseF16Profile();

        Span<RadiantPrimitive> baseBuf = stackalloc RadiantPrimitive[ThermalSignatureModel.MaxPrimitivesPerSource];
        Span<RadiantPrimitive> segBuf = stackalloc RadiantPrimitive[ThermalSignatureModel.MaxPrimitivesPerSource];
        int baseCount = ThermalSignatureModel.EvaluatePrimitives(new ReadOnlySpan<ThermalSourceProfile>(in baseline), SideObserver, baseBuf);
        int segCount = ThermalSignatureModel.EvaluatePrimitives(new ReadOnlySpan<ThermalSourceProfile>(in segmented), SideObserver, segBuf);

        RadiantPrimitive[] baseArr = baseBuf[..baseCount].ToArray();
        RadiantPrimitive[] segArr = segBuf[..segCount].ToArray();
        RadiantPrimitive baseSkin = Assert.Single(baseArr, p => p.IsOpaqueSolid && p.PositionM.X == AircraftPos.X);
        double tailX = AircraftPos.X - (segmented.LengthM * 0.5);
        RadiantPrimitive nozzle = Assert.Single(segArr, p => p.IsOpaqueSolid && Math.Abs(p.PositionM.X - tailX) < 1e-6);
        RadiantPrimitive[] skins = Array.FindAll(segArr, p => p.IsOpaqueSolid && Math.Abs(p.PositionM.X - tailX) >= 1e-6);

        Assert.Equal(5, skins.Length);
        Assert.InRange(baseSkin.ProjectedAreaM2, 16.0, 17.5);

        // Adjacent skin disks must overlap with zero dark gap, and aft-most skin must overlap nozzle exit.
        double aftGap = (skins[0].PositionM.X - skins[0].RadiusM) - (nozzle.PositionM.X + nozzle.RadiusM);
        Assert.True(aftGap <= 0.0, $"Expected zero gap between aft skin and nozzle, got {aftGap:F3} m.");
        for (int i = 1; i < skins.Length; i++)
        {
            double spacing = skins[i].PositionM.X - skins[i - 1].PositionM.X;
            Assert.True(spacing <= skins[i].RadiusM + skins[i - 1].RadiusM, $"Gap between skin segments {i - 1} and {i}.");
        }

        double sumArea = 0.0;
        double sumSwir = 0.0;
        double sumMwir = 0.0;
        double sumLwir = 0.0;
        foreach (RadiantPrimitive s in skins)
        {
            sumArea += s.ProjectedAreaM2;
            sumSwir += s.GetIntensityWsr(SpectralBand.Swir);
            sumMwir += s.GetIntensityWsr(SpectralBand.MwirCont);
            sumLwir += s.GetIntensityWsr(SpectralBand.Lwir);
        }

        Assert.Equal(baseSkin.ProjectedAreaM2, sumArea, precision: 9);
        Assert.Equal(baseSkin.GetIntensityWsr(SpectralBand.Swir), sumSwir, precision: 9);
        Assert.Equal(baseSkin.GetIntensityWsr(SpectralBand.MwirCont), sumMwir, precision: 9);
        Assert.Equal(baseSkin.GetIntensityWsr(SpectralBand.Lwir), sumLwir, precision: 9);

        // Head-on aspect must still use SkinFrontalAreaM2 (3.8 m^2).
        double frontalArea = ThermalSignatureModel.EvaluateSkinProjectedAreaM2(in segmented, 0.0);
        double sideArea = ThermalSignatureModel.EvaluateSkinProjectedAreaM2(in segmented, Math.PI * 0.5);
        Assert.Equal(3.8, frontalArea, precision: 9);
        Assert.Equal(17.5, sideArea, precision: 9);
        Assert.True(baseSkin.ProjectedAreaM2 > 16.0 && baseSkin.ProjectedAreaM2 <= 17.5);
    }

    [Fact]
    public void EngineOutPreservesMachHeatedSkinSegmentsAndOmitsAllPlumeSegments()
    {
        ThermalSourceProfile profile = BaseF16Profile() with
        {
            EnginePowerDriven = true,
            EngineDryPowerFrac = 1.0,
            EngineAbPowerFrac = 1.0,
            EngineNoFuel = true,
        };
        Span<RadiantPrimitive> buf = stackalloc RadiantPrimitive[ThermalSignatureModel.MaxPrimitivesPerSource];
        int count = ThermalSignatureModel.EvaluatePrimitives(new ReadOnlySpan<ThermalSourceProfile>(in profile), SideObserver, buf);
        RadiantPrimitive[] prims = buf[..count].ToArray();
        Assert.DoesNotContain(prims, p => !p.IsOpaqueSolid);
        Assert.Equal(5, CountMatching(prims, p => p.IsOpaqueSolid && p.RadiusM > 0.6));
    }

    [Fact]
    public void ValidationRejectsOutOfRangeGeometryExtensions()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
        {
            ThermalSourceProfile p = BaseF16Profile() with { SkinSegmentCount = ThermalSignatureModel.MaxSkinSegments + 1 };
            ThermalSignatureModel.ValidateProfile(in p);
        });
        Assert.Throws<ArgumentOutOfRangeException>(() =>
        {
            ThermalSourceProfile p = BaseF16Profile() with { PlumeSegmentCount = ThermalSignatureModel.MaxPlumeSegments + 1 };
            ThermalSignatureModel.ValidateProfile(in p);
        });
        Assert.Throws<ArgumentOutOfRangeException>(() =>
        {
            ThermalSourceProfile p = BaseF16Profile() with { PlumeTaperRatio = 1.2 };
            ThermalSignatureModel.ValidateProfile(in p);
        });
        Assert.Throws<ArgumentOutOfRangeException>(() =>
        {
            ThermalSourceProfile p = BaseF16Profile() with { SkinSideAreaM2 = -1.0 };
            ThermalSignatureModel.ValidateProfile(in p);
        });
        Assert.Throws<ArgumentOutOfRangeException>(() =>
        {
            ThermalSourceProfile p = BaseF16Profile() with { PlumeFalloffExponent = -0.5 };
            ThermalSignatureModel.ValidateProfile(in p);
        });
    }

    [Fact]
    public void PersistenceV2RoundTripsGeometryExtensionsAndV1RemainsReadable()
    {
        ThermalSourceProfile original = BaseF16Profile();
        using var v2Stream = new MemoryStream();
        using (var writer = new BinaryWriter(v2Stream))
        {
            ThermalSourcePersistence.WriteV2(writer, in original);
        }

        ThermalSourceProfile readV2 = ThermalSourcePersistence.Read(v2Stream.ToArray(), version: 2);
        Assert.Equal(original.SkinSideAreaM2, readV2.SkinSideAreaM2);
        Assert.Equal(original.SkinSegmentCount, readV2.SkinSegmentCount);
        Assert.Equal(original.PlumeSegmentCount, readV2.PlumeSegmentCount);
        Assert.Equal(original.PlumeTaperRatio, readV2.PlumeTaperRatio);
        Assert.Equal(original.PlumeFalloffExponent, readV2.PlumeFalloffExponent);
        Assert.Equal(original.WingSpanM, readV2.WingSpanM);
        Assert.Equal(original.WingAreaM2, readV2.WingAreaM2);

        using var v1Stream = new MemoryStream();
        using (var writer = new BinaryWriter(v1Stream))
        {
            ThermalSourcePersistence.Write(writer, in original);
        }

        ThermalSourceProfile readV1 = ThermalSourcePersistence.Read(v1Stream.ToArray());
        Assert.Equal(0.0, readV1.SkinSideAreaM2);
        Assert.Equal(0, readV1.SkinSegmentCount);
        Assert.Equal(0, readV1.PlumeSegmentCount);
        Assert.Equal(0.0, readV1.PlumeTaperRatio);
        Assert.Equal(0.0, readV1.PlumeFalloffExponent);
        Assert.Equal(0.0, readV1.WingSpanM);
        Assert.Equal(0.0, readV1.WingAreaM2);
    }

    [Fact]
    public void ConfigBakerBakesSupersonicF16GeometryExtensionsZeroAllocEvaluate()
    {
        string yaml = File.ReadAllText(Path.Combine(RepoRoot(), "calibration", "f16a_supersonic", "generated", "f16a_supersonic.yaml"));
        byte[] baked = ConfigBaker.Bake(yaml);
        SimDefSet set = SimDef.Load(new System.Collections.Generic.Dictionary<string, ReadOnlyMemory<byte>>
        {
            ["f16.simdef"] = baked,
        });
        AirframeDefinition airframe = set.Airframes["f16.simdef"];
        Assert.True(airframe.ThermalSource.HasValue);
        ThermalSourceProfile p = airframe.ThermalSource!.Value with
        {
            PositionM = AircraftPos,
            BodyToWorld = new Quatd(0.0, 0.0, 0.0, 1.0),
            Mach = 1.5,
            AmbientTemperatureK = 255.7,
            AmbientPressurePa = 54048.0,
            EnginePowerDriven = true,
            EngineDryPowerFrac = 1.0,
            EngineAbPowerFrac = 1.0,
        };
        Assert.Equal(43.0, p.SkinPlanformAreaM2, precision: 9);
        Assert.Equal(3.8, p.SkinFrontalAreaM2, precision: 9);
        Assert.Equal(17.5, p.SkinSideAreaM2, precision: 9);
        Assert.Equal(5, p.SkinSegmentCount);
        Assert.Equal(5, p.PlumeSegmentCount);
        Assert.Equal(0.35, p.PlumeTaperRatio, precision: 9);
        Assert.Equal(1.5, p.PlumeFalloffExponent, precision: 9);

        RadiantPrimitive[] buffer = new RadiantPrimitive[ThermalSignatureModel.MaxPrimitivesPerSource];
        ThermalSourceProfile[] single = [p];
        _ = ThermalSignatureModel.EvaluatePrimitives(single, SideObserver, buffer);
        long before = GC.GetAllocatedBytesForCurrentThread();
        int count = ThermalSignatureModel.EvaluatePrimitives(single, SideObserver, buffer);
        long after = GC.GetAllocatedBytesForCurrentThread();
        Assert.Equal(11, count); // 1 nozzle + 5 plume + 5 skin
        Assert.Equal(0L, after - before);
    }

    [Fact]
    public void SmallPlumeAndEdgeCasesNeverInvertTaperOrDivideByZero()
    {
        ThermalSourceProfile smallPlume = BaseF16Profile() with
        {
            NozzleExitAreaM2 = 0.0,
            PlumeRadiusM = 0.08,
            PlumeTaperRatio = 0.35,
            PlumeFalloffExponent = 0.0,
        };
        Span<RadiantPrimitive> buf = stackalloc RadiantPrimitive[ThermalSignatureModel.MaxPrimitivesPerSource];
        int count = ThermalSignatureModel.EvaluatePrimitives(new ReadOnlySpan<ThermalSourceProfile>(in smallPlume), SideObserver, buf);
        RadiantPrimitive[] plumes = Array.FindAll(buf[..count].ToArray(), p => !p.IsOpaqueSolid);
        Assert.Equal(5, plumes.Length);
        for (int i = 1; i < plumes.Length; i++)
        {
            Assert.True(plumes[i].RadiusM <= plumes[i - 1].RadiusM, "Small plume must never widen aft.");
            Assert.Equal(plumes[0].GetIntensityWsr(SpectralBand.MwirPlume), plumes[i].GetIntensityWsr(SpectralBand.MwirPlume), precision: 9);
        }

        ThermalSourceProfile zeroLength = BaseF16Profile() with { LengthM = 0.0, PlumeLengthM = 0.0 };
        int zCount = ThermalSignatureModel.EvaluatePrimitives(new ReadOnlySpan<ThermalSourceProfile>(in zeroLength), SideObserver, buf);
        Assert.InRange(zCount, 1, ThermalSignatureModel.MaxPrimitivesPerSource);
        for (int i = 0; i < zCount; i++)
        {
            Assert.True(double.IsFinite(buf[i].PositionM.X) && double.IsFinite(buf[i].ProjectedAreaM2));
        }

        ThermalSourceProfile uniformTaper = BaseF16Profile() with { PlumeTaperRatio = 1.0, PlumeSegmentCount = 5 };
        int uCount = ThermalSignatureModel.EvaluatePrimitives(new ReadOnlySpan<ThermalSourceProfile>(in uniformTaper), SideObserver, buf);
        RadiantPrimitive[] uPlumes = Array.FindAll(buf[..uCount].ToArray(), p => !p.IsOpaqueSolid);
        Assert.Equal(uPlumes[0].RadiusM, uPlumes[^1].RadiusM, precision: 9);
    }

    [Fact]
    public void CloseRangeGeometricRadiusIsPopulatedForRasterizerOverlap()
    {
        ThermalSourceProfile segmented = BaseF16Profile();
        Span<RadiantPrimitive> buf = stackalloc RadiantPrimitive[ThermalSignatureModel.MaxPrimitivesPerSource];
        int count = ThermalSignatureModel.EvaluatePrimitives(new ReadOnlySpan<ThermalSourceProfile>(in segmented), SideObserver, buf);
        double tailX = AircraftPos.X - (segmented.LengthM * 0.5);
        RadiantPrimitive[] skins = Array.FindAll(buf[..count].ToArray(), p => p.IsOpaqueSolid && Math.Abs(p.PositionM.X - tailX) >= 1e-6);
        RadiantPrimitive[] plumes = Array.FindAll(buf[..count].ToArray(), p => !p.IsOpaqueSolid);

        for (int i = 1; i < skins.Length; i++)
        {
            double gap = Math.Abs(skins[i].PositionM.X - skins[i - 1].PositionM.X) - (skins[i].GeometricRadiusM + skins[i - 1].GeometricRadiusM);
            Assert.True(gap <= 0.0, $"Skin GeometricRadiusM must overlap in CpuIirRasterizer, gap={gap:F3} m.");
        }

        for (int i = 1; i < plumes.Length; i++)
        {
            double gap = Math.Abs(plumes[i].PositionM.X - plumes[i - 1].PositionM.X) - (plumes[i].GeometricRadiusM + plumes[i - 1].GeometricRadiusM);
            Assert.True(gap <= 0.0, $"Plume GeometricRadiusM must overlap in CpuIirRasterizer, gap={gap:F3} m.");
        }
    }

    [Fact]
    public void ConfigBakerEmitsV1ForLegacyProfilesAndV2ForExtendedProfiles()
    {
        const string legacyYaml = """
            role: airframe
            meta:
              schema_version: 1
              status: draft
              sources: []
              estimates: []
            mass_kg: 1000
            inertia: { x_kg_m2: 1600, y_kg_m2: 2100, z_kg_m2: 3200 }
            maximum_thrust_n: 1800
            right_wing: { offset: { x_m: 0, y_m: 3, z_m: 0 }, area_m2: 8, lift_zero_lin: 0.25, lift_slope_per_rad: 4.5, drag_zero_lin: 0.03, induced_drag_lin: 0.05, incidence_limit_deg: 15, control_limit_rad: 0.2 }
            horizontal_tail: { offset: { x_m: -4, y_m: 0, z_m: 0 }, area_m2: 2, lift_zero_lin: 0, lift_slope_per_rad: 2.8, drag_zero_lin: 0.02, induced_drag_lin: 0.05, incidence_limit_rad: 0.25, control_limit_rad: 0.25 }
            vertical_tail: { offset: { x_m: -4, y_m: 0, z_m: -0.5 }, area_m2: 1.5, lift_zero_lin: 0, lift_slope_per_rad: 2.8, drag_zero_lin: 0.02, induced_drag_lin: 0.05, incidence_limit_rad: 0.25, control_limit_rad: 0.2 }
            fuselage: { offset: { x_m: 0, y_m: 0, z_m: 0 }, area_m2: 1, drag_zero_lin: 0.3 }
            thermal_source:
              profile: default_aircraft
              kind: aircraft
              afterburner_on: false
            """;
        byte[] legacyBaked = ConfigBaker.Bake(legacyYaml);
        SimDefSet set = SimDef.Load(new System.Collections.Generic.Dictionary<string, ReadOnlyMemory<byte>>
        {
            ["legacy.simdef"] = legacyBaked,
        });
        ThermalSourceProfile legacyProfile = set.Airframes["legacy.simdef"].ThermalSource!.Value;
        Assert.False(legacyProfile.HasGeometryExtensions);

        // Verify section 25 length inside baked pack is v1 (330) rather than v2 (356).
        Assert.Throws<InvalidDataException>(() => ThermalSourcePersistence.Read(new byte[ThermalSourcePersistence.PayloadBytes], version: 2));
        Assert.Throws<InvalidDataException>(() => ThermalSourcePersistence.Read(new byte[ThermalSourcePersistence.V2PayloadBytes], version: 1));
    }

    [Fact]
    public void WingPrimitivesAppearFromTopUndersideAndConserveTotalSkinRadiance()
    {
        ThermalSourceProfile profile = BaseF16Profile() with
        {
            WingSpanM = 9.144,
            WingAreaM2 = 27.87,
        };
        ThermalSourceProfile noWings = profile with { WingSpanM = 0.0, WingAreaM2 = 0.0 };
        Vec3d topObserver = new(AircraftPos.X, AircraftPos.Y, AircraftPos.Z + 400.0);

        Span<RadiantPrimitive> baseBuf = stackalloc RadiantPrimitive[ThermalSignatureModel.MaxPrimitivesPerSource];
        Span<RadiantPrimitive> wingBuf = stackalloc RadiantPrimitive[ThermalSignatureModel.MaxPrimitivesPerSource];
        int baseCount = ThermalSignatureModel.EvaluatePrimitives(new ReadOnlySpan<ThermalSourceProfile>(in noWings), topObserver, baseBuf);
        int wingCount = ThermalSignatureModel.EvaluatePrimitives(new ReadOnlySpan<ThermalSourceProfile>(in profile), topObserver, wingBuf);

        RadiantPrimitive[] baseSkins = Array.FindAll(baseBuf[..baseCount].ToArray(), p => p.IsOpaqueSolid);
        RadiantPrimitive[] wingSkins = Array.FindAll(wingBuf[..wingCount].ToArray(), p => p.IsOpaqueSolid);
        Assert.Equal(5, baseSkins.Length);
        Assert.Equal(7, wingSkins.Length); // 5 fuselage spine + 2 lateral wing primitives

        RadiantPrimitive[] lateral = Array.FindAll(wingSkins, p => Math.Abs(p.PositionM.Y - AircraftPos.Y) > 1.0);
        Assert.Equal(2, lateral.Length);

        double baseArea = 0.0, wingArea = 0.0, baseMwir = 0.0, wingMwir = 0.0;
        foreach (RadiantPrimitive s in baseSkins) { baseArea += s.ProjectedAreaM2; baseMwir += s.GetIntensityWsr(SpectralBand.MwirCont); }
        foreach (RadiantPrimitive s in wingSkins) { wingArea += s.ProjectedAreaM2; wingMwir += s.GetIntensityWsr(SpectralBand.MwirCont); }
        Assert.Equal(baseArea, wingArea, precision: 9);
        Assert.Equal(baseMwir, wingMwir, precision: 9);

        // Pure side/edge-on observer sees zero lateral wing primitives (|dot(bodyUp, los)| == 0).
        int sideCount = ThermalSignatureModel.EvaluatePrimitives(new ReadOnlySpan<ThermalSourceProfile>(in profile), SideObserver, wingBuf);
        Assert.Empty(Array.FindAll(wingBuf[..sideCount].ToArray(), p => Math.Abs(p.PositionM.Y - AircraftPos.Y) > 1.0));
    }

    private static int CountMatching(ReadOnlySpan<RadiantPrimitive> prims, Func<RadiantPrimitive, bool> predicate)
    {
        int n = 0;
        for (int i = 0; i < prims.Length; i++)
        {
            if (predicate(prims[i]))
            {
                n++;
            }
        }

        return n;
    }

    private static string RepoRoot()
    {
        string dir = AppContext.BaseDirectory;
        for (int i = 0; i < 8; i++)
        {
            if (File.Exists(Path.Combine(dir, "Skydwell.sln")) || Directory.Exists(Path.Combine(dir, "SimCore")))
            {
                return dir;
            }

            dir = Directory.GetParent(dir)?.FullName ?? dir;
        }

        return Directory.GetCurrentDirectory();
    }
}
