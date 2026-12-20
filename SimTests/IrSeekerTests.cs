using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using SimCli;
using SimCore;
using SimCore.Contracts;
using Xunit;

namespace SimTests;

/// <summary>
/// Phase 4B blind Gen 1-3 infrared seeker kernel tests (<see cref="IrSeekerKernel"/>).
/// Every test drives the kernel only with blind physical observables: <see cref="RadiantPrimitive"/>
/// streams, <see cref="DircmBeam"/> on-dome irradiance and the shared <see cref="OpticalEnvironment"/>.
/// No world, entity, flare-identity or gameplay state is visible to the kernel.
/// </summary>
public sealed class IrSeekerTests
{
    private const double Dt = 0.01;
    private const double Pi = Math.PI;
    private static readonly Vec3d SensorPos = new(0.0, 0.0, 5000.0);
    private static Vec3d SensorVel => default;
    private static readonly Quatd IdentityBody = new(0.0, 0.0, 0.0, 1.0);

    private static readonly OpticalEnvironment NightEnv = MakeEnv(false);
    private static readonly OpticalEnvironment DayEnv = MakeEnv(true);

    private static OpticalEnvironment MakeEnv(bool day) => new()
    {
        Atmosphere = new AtmosphereService(0.0, ReadOnlySpan<WindKnot>.Empty),
        SunDirectionWorld = day ? new Vec3d(0.0, 0.0, 1.0) : new Vec3d(0.0, 0.0, -1.0),
    };

    // ------------------------------------------------------------------ geometry helpers

    private static Vec3d Dir(Vec3d from, Vec3d to) => new(to.X - from.X, to.Y - from.Y, to.Z - from.Z);

    private static double AngleDeg(Vec3d a, Vec3d b)
    {
        double dot = (a.X * b.X) + (a.Y * b.Y) + (a.Z * b.Z);
        double na = Math.Sqrt((a.X * a.X) + (a.Y * a.Y) + (a.Z * a.Z));
        double nb = Math.Sqrt((b.X * b.X) + (b.Y * b.Y) + (b.Z * b.Z));
        double c = Math.Clamp(dot / (na * nb), -1.0, 1.0);
        return Math.Acos(c) * 180.0 / Pi;
    }

    private static ThermalSourceProfile Aircraft(Vec3d pos, Vec3d vel, double headingRad, double mach, bool ab)
    {
        double yaw = (Pi / 2.0) - headingRad;
        Quatd q = FrameRotation.BodyToWorld(yaw, 0.0, 0.0);
        return ThermalSourceProfile.DefaultAircraft with
        {
            PositionM = pos,
            VelocityMps = vel,
            BodyToWorld = q,
            Mach = mach,
            AfterburnerOn = ab,
            ThrottleLin = ab ? 1.0 : 0.85,
        };
    }

    private static ThermalSourceProfile AircraftAt(Vec3d pos, double headingRad, double mach, bool ab)
    {
        double speed = mach * 320.0;
        return Aircraft(pos, new Vec3d(Math.Cos(headingRad) * speed, Math.Sin(headingRad) * speed, 0.0), headingRad, mach, ab);
    }

    /// <summary>Aircraft primitives at a world position with heading in radians.</summary>
    private static RadiantPrimitive[] AircraftPrims(Vec3d pos, double headingRad, double mach, bool ab)
    {
        Span<RadiantPrimitive> buf = stackalloc RadiantPrimitive[64];
        ThermalSourceProfile p = AircraftAt(pos, headingRad, mach, ab);
        int n = ThermalSignatureModel.EvaluatePrimitives(new ReadOnlySpan<ThermalSourceProfile>(in p), SensorPos, buf);
        return buf[..n].ToArray();
    }

    /// <summary>Tail-aspect aircraft at (range, 0, 5000) m flying directly away along +X.</summary>
    private static RadiantPrimitive[] Tail(double range, double mach = 0.85, bool ab = false)
        => AircraftPrims(new Vec3d(range, 0.0, 5000.0), 0.0, mach, ab);

    /// <summary>Head-on aircraft at (range, 0, 5000) m flying directly at the sensor along -X.</summary>
    private static RadiantPrimitive[] Head(double range, double mach = 0.9)
        => AircraftPrims(new Vec3d(range, 0.0, 5000.0), Pi, mach, false);

    // ------------------------------------------------------------------ flare fixtures

    private static readonly Lazy<Dictionary<string, BallisticDefinition>> FlareDefs = new(LoadFlares);

    private static Dictionary<string, BallisticDefinition> LoadFlares()
    {
        var sources = new Dictionary<string, ReadOnlyMemory<byte>>
        {
            ["mtv.simdef"] = ConfigBaker.Bake(FlareYaml()),
            ["spectral.simdef"] = ConfigBaker.Bake(FlareYaml(swirPeakWsr: 65.0, mwirContPeakWsr: 80.0, mwirPlumePeakWsr: 600.0, lwirPeakWsr: 80.0)),
            ["uvmtv.simdef"] = ConfigBaker.Bake(FlareYaml(nearUvPeakWsr: 300.0)),
            ["default.simdef"] = ConfigBaker.Bake(FlareYaml(swirPeakWsr: 120.0, mwirContPeakWsr: 60.0, mwirPlumePeakWsr: 300.0, lwirPeakWsr: 80.0)),
        };
        SimDefSet set = SimDef.Load(sources);
        return new Dictionary<string, BallisticDefinition>
        {
            ["mtv"] = set.Ballistics["mtv.simdef"],
            ["spectral"] = set.Ballistics["spectral.simdef"],
            ["uvmtv"] = set.Ballistics["uvmtv.simdef"],
            ["default"] = set.Ballistics["default.simdef"],
        };
    }

    /// <summary>
    /// Bakes a physical MTV flare fixture (0.25 kg, 4.5 s burn, 0.08 s rise, 80 N thruster for 0.8 s).
    /// Default peaks are the calibrated continuum-only MTV source: SWIR 400, MWIR_Cont 246,
    /// MWIR_Plume 0, LWIR 100 W/sr (raw MWIR/SWIR = 0.615, so a two-colour seeker rejects it at
    /// every range while a single-band MWIR rosette sees it as a bright emitter).
    /// </summary>
    private static string FlareYaml(
        double swirPeakWsr = 400.0, double mwirContPeakWsr = 246.0, double mwirPlumePeakWsr = 0.0,
        double lwirPeakWsr = 100.0, double nearUvPeakWsr = 0.0, double uvcPeakWsr = 0.0)
    {
        var b = new StringBuilder();
        string[] lines =
        {
            "role: ballistic", "kind: flare", "mass_kg: 0.25", "caliber_m: 0.05", "dispersion_rad: 0.0",
            "cd_curve:", "  - [0.0, 0.6]", "  - [1.0, 0.7]", "  - [3.0, 0.9]",
            "decoy:", "  bloom_time_s: 0.2", "  bloom_area_multiplier: 4.0", "  burn_time_s: 4.5", "  peak_intensity: 1.0",
            "flare_thermal:",
            "  rise_time_s: 0.08", "  burn_time_s: 4.5", "  min_mass_fraction: 0.35",
            "  thruster_force_n: 80.0", "  thruster_burn_s: 0.8", "  uvc_peak_wsr: " + uvcPeakWsr.ToString("R", CultureInfo.InvariantCulture),
            "  near_uv_peak_wsr: " + nearUvPeakWsr.ToString("R", CultureInfo.InvariantCulture),
            "  swir_peak_wsr: " + swirPeakWsr.ToString("R", CultureInfo.InvariantCulture),
            "  mwir_cont_peak_wsr: " + mwirContPeakWsr.ToString("R", CultureInfo.InvariantCulture),
            "  mwir_plume_peak_wsr: " + mwirPlumePeakWsr.ToString("R", CultureInfo.InvariantCulture),
            "  lwir_peak_wsr: " + lwirPeakWsr.ToString("R", CultureInfo.InvariantCulture),
        };
        foreach (string line in lines)
        {
            b.Append(line).Append('\n');
        }

        return b.ToString();
    }

    private static RadiantPrimitive FlarePrim(string name, Vec3d pos, Vec3d vel, double age)
    {
        var state = new BallisticState(pos, vel, age, true, 1.0);
        return FlareDefs.Value[name].EvaluateRadiantPrimitive(in state);
    }

    private static bool FlareIsLive(in RadiantPrimitive p)
        => p.IntensitiesWsr[(int)SpectralBand.Swir] > 0.0 || p.IntensitiesWsr[(int)SpectralBand.MwirPlume] > 0.0 || p.IntensitiesWsr[(int)SpectralBand.Lwir] > 0.0;

    // ------------------------------------------------------------------ kernel step / probe helpers

    private static bool Step(
        in IrSeekerSpec spec, in IrSeekerState prior, ReadOnlySpan<RadiantPrimitive> prims, double t,
        out IrSeekerState next, out OrdnanceTrackEstimate est, out IrSeekerDiagnostics diag)
        => IrSeekerKernel.Evaluate(in spec, in prior, prims, ReadOnlySpan<DircmBeam>.Empty, NightEnv, SensorPos, SensorVel, IdentityBody, t, Dt, out next, out est, out diag);

    private static bool StepCore(
        in IrSeekerSpec spec, in IrSeekerState prior, RadiantPrimitive[] prims, ReadOnlySpan<DircmBeam> beams, OpticalEnvironment env,
        double t, out IrSeekerState next, out OrdnanceTrackEstimate est, out IrSeekerDiagnostics diag)
        => IrSeekerKernel.Evaluate(in spec, in prior, prims, beams, env, SensorPos, SensorVel, IdentityBody, t, Dt, out next, out est, out diag);

    private sealed class ProbeTick
    {
        public bool Tone;
        public IrSeekerState State;
        public OrdnanceTrackEstimate Est;
        public IrSeekerDiagnostics Diag;
    }

    /// <summary>Drives a static primitive set from an initialized seeker for a fixed number of ticks.</summary>
    private static ProbeTick[] ProbeTicks(IrSeekerSpec spec, RadiantPrimitive[] prims, int ticks, OpticalEnvironment? env = null, DircmBeam[]? beamsPerTick = null)
    {
        OpticalEnvironment useEnv = env ?? NightEnv;
        var result = new ProbeTick[ticks];
        IrSeekerState state = IrSeekerKernel.InitializeState(in spec);
        for (int i = 0; i < ticks; i++)
        {
            ReadOnlySpan<DircmBeam> beamSpan = beamsPerTick is null ? ReadOnlySpan<DircmBeam>.Empty : beamsPerTick.AsSpan(i, 1);
            bool tone = IrSeekerKernel.Evaluate(in spec, in state, prims, beamSpan, useEnv, SensorPos, SensorVel, IdentityBody, i * Dt, Dt, out IrSeekerState next, out OrdnanceTrackEstimate est, out IrSeekerDiagnostics d);
            state = next;
            result[i] = new ProbeTick { Tone = tone, State = next, Est = est, Diag = d };
        }

        return result;
    }

    private static ProbeTick ProbeStatic(IrSeekerSpec spec, RadiantPrimitive[] prims, bool day = false, int ticks = 8)
    {
        ProbeTick[] ticksOut = ProbeTicks(spec, prims, ticks, day ? DayEnv : NightEnv);
        return ticksOut[^1];
    }

    // ------------------------------------------------------------------ state hash helper

    private static byte[] StateHash(in IrSeekerState state)
    {
        using var ms = new MemoryStream();
        using (var writer = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true))
        {
            IrSeekerKernel.WriteStateHash(in state, writer);
            writer.Flush();
        }

        return ms.ToArray();
    }

    private static string Hex(byte[] bytes)
    {
        var sb = new StringBuilder(bytes.Length * 2);
        foreach (byte b in bytes)
        {
            sb.Append(b.ToString("x2", CultureInfo.InvariantCulture));
        }

        return sb.ToString();
    }

    // =====================================================================================
    // Spec defaults, validation, state initialization, hashing and invariants
    // =====================================================================================

    [Fact]
    public void DefaultSpecsExposeDocumentedKnobsAndValidateForEveryGeneration()
    {
        const double halfDegreeRad = 0.008726646259971648;
        IrSeekerSpec g1 = IrSeekerSpec.Default(IrSeekerKind.Gen1Reticle);
        IrSeekerSpec g2 = IrSeekerSpec.Default(IrSeekerKind.Gen2Rosette);
        IrSeekerSpec g3 = IrSeekerSpec.Default(IrSeekerKind.Gen3TwoColor);
        IrSeekerSpec g3Uv = IrSeekerSpec.Default(IrSeekerKind.Gen3TwoColor, IrSeekerMode.TwoColorNearUv);
        g1.Validate();
        g2.Validate();
        g3.Validate();
        g3Uv.Validate();

        // Gen 1 uncooled PbS SWIR reticle: unchanged defaults. Its scan/tracking FOV and the
        // legacy single-pixel IFOV are both 0.05 rad.
        Assert.Equal(IrSeekerKind.Gen1Reticle, g1.Kind);
        Assert.Equal(IrSeekerMode.None, g1.PreferredMode);
        Assert.Equal(5.0e-8, g1.NoiseEquivalentIrradianceWm2);
        Assert.Equal(5.0e-8, g1.UncooledNoiseEquivalentIrradianceWm2);
        Assert.Equal(0.0, g1.CoolantDurationS);
        Assert.Equal(0.05, g1.FieldOfViewRad);
        Assert.Equal(0.05, g1.ScanFovRad);
        Assert.Equal(0.05, g1.IfovRad);
        Assert.Equal(0.45, g1.GimbalLimitRad);
        Assert.Equal(1.0471975511965976, g1.MaxSlewRateRadps);
        Assert.Equal(1.5, g1.ReticleGainRadpsPerUnit);
        Assert.Equal(100.0, g1.ReticleSpinHz);
        Assert.Equal(0.15, g1.DeadZoneRadius);
        Assert.Equal(0.45, g1.LinearZoneRadius);

        // Gen 2 cooled InSb rosette: sky-background-limited read noise 5e-8 W/m^2 with the
        // calibrated 0.007 rad INSTANTANEOUS pixel FOV, separate from the 0.035 rad scan gate;
        // MWIR BLIP coefficient 4.2e-9; acquisition/track 5.5/2.75; kinematic IRCCM eta 1.2 and
        // a 0.10 s tracked-energy baseline EMA (fast enough not to false-trigger on closure ramps
        // while still slower than the 0.08 s flare rise).
        Assert.Equal(IrSeekerKind.Gen2Rosette, g2.Kind);
        Assert.Equal(5.0e-8, g2.NoiseEquivalentIrradianceWm2);
        Assert.Equal(2.0e-5, g2.UncooledNoiseEquivalentIrradianceWm2);
        Assert.Equal(60.0, g2.CoolantDurationS);
        Assert.Equal(0.035, g2.FieldOfViewRad);
        Assert.Equal(0.035, g2.ScanFovRad);
        Assert.Equal(0.007, g2.IfovRad);
        Assert.Equal(0.9, g2.GimbalLimitRad);
        Assert.Equal(1.0471975511965976, g2.MaxSlewRateRadps);
        Assert.Equal(1.4, g2.ReticleGainRadpsPerUnit);
        Assert.Equal(275.0, g2.ReticleSpinHz);
        Assert.Equal(5.5, g2.AcquisitionSnrThreshold);
        Assert.Equal(2.75, g2.TrackSnrThreshold);
        Assert.Equal(2.75, g2.TrackDropSnrThreshold);
        Assert.Equal(4.2e-9, g2.MwirBlipNoiseCoefficientWm2);
        Assert.Equal(1.2, g2.IrccmBrightnessJumpEta);
        Assert.Equal(0.10, g2.IrccmBrightnessBaselineTauS);

        // Gen 3 dual-band / near-UV: unchanged cooled detector defaults; IFOV equals the 0.035 rad
        // scan/tracking FOV (a single pixel spans the full gate).
        Assert.Equal(IrSeekerKind.Gen3TwoColor, g3.Kind);
        Assert.Equal(1.0e-10, g3.NoiseEquivalentIrradianceWm2);
        Assert.Equal(2.0e-5, g3.UncooledNoiseEquivalentIrradianceWm2);
        Assert.Equal(60.0, g3.CoolantDurationS);
        Assert.Equal(0.035, g3.FieldOfViewRad);
        Assert.Equal(0.035, g3.ScanFovRad);
        Assert.Equal(0.035, g3.IfovRad);
        Assert.Equal(1.0471975511965976, g3.GimbalLimitRad);
        Assert.Equal(1.3089969389957472, g3.MaxSlewRateRadps);
        Assert.Equal(1.6, g3.ReticleGainRadpsPerUnit);
        Assert.Equal(275.0, g3.ReticleSpinHz);
        Assert.Equal(2.0, g3.AcquisitionSnrThreshold);
        Assert.Equal(1.4, g3.TrackSnrThreshold);
        Assert.Equal(1.4, g3.TrackDropSnrThreshold);
        Assert.Equal(8.0e-11, g3.MwirBlipNoiseCoefficientWm2);
        Assert.Equal(1.5, g3.IrccmBrightnessJumpEta);
        Assert.Equal(0.5, g3.IrccmBrightnessBaselineTauS);
        Assert.Equal(IrSeekerMode.TwoColorNearUv, g3Uv.PreferredMode);
        Assert.Equal(0.035, g3Uv.IfovRad);
        Assert.Equal(1.0e-10, g3Uv.NoiseEquivalentIrradianceWm2);

        // The init aliases are the same persisted values, not a second copy.
        Assert.Equal(g1.FieldOfViewRad, g1.ScanFovRad);
        Assert.Equal(g2.FieldOfViewRad, g2.ScanFovRad);
        Assert.Equal(g3.FieldOfViewRad, g3.ScanFovRad);
        Assert.Equal(g1.TrackSnrThreshold, g1.TrackDropSnrThreshold);
        Assert.Equal(g2.TrackSnrThreshold, g2.TrackDropSnrThreshold);
        Assert.Equal(g3.TrackSnrThreshold, g3.TrackDropSnrThreshold);

        // Shared defaults across all three generations.
        foreach (IrSeekerSpec spec in new[] { g1, g2, g3 })
        {
            Assert.Equal(5.0, spec.MaxLosRateRadps);
            Assert.Equal(halfDegreeRad, spec.IrccmCentroidStepRad);
            Assert.Equal(0.4, spec.IrccmCoastMinS);
            Assert.Equal(1.2, spec.IrccmCoastMaxS);
            Assert.Equal(0.8, spec.IrccmCoastDurationS);
            Assert.Equal(0.01308996938995747, spec.IrccmNarrowGateRad, 15);
            Assert.Equal(0.25, spec.IrccmCoastRateDecayPerS);
            // Abruptness guard: in addition to the EMA ratio > eta, the raw one-tick step excess must
            // be at least 0.15 of the EMA-lag excess: (E/E_raw - 1) > 0.15 * (E/E_ema - 1). It applies
            // to the Gen 2 and Gen 3 RosetteFallback IRCCM branches; all three defaults expose the
            // same 0.15 knob (valid in [0, 1]; 0 disables the guard).
            Assert.Equal(0.15, spec.IrccmBrightnessMinStepRatio);
            Assert.Equal(2.0, spec.IrccmLampFrequencyToleranceHz);
            Assert.Equal(1.5, spec.TwoColorRatioThreshold);
            Assert.Equal(1.0e-18, spec.TwoColorNoiseFloorWm2);
            Assert.Equal(1.0e-8, spec.NearUvNegativeThresholdWm2);
            Assert.Equal(5.0e-8, spec.NearUvNoiseEquivalentIrradianceWm2);
            Assert.Equal(1.0e-5, spec.NearUvDaylightThresholdWm2);
            Assert.Equal(0.2617993877991494, spec.SunExclusionHalfAngleRad);
            Assert.Equal(1.0e-3, spec.SunDazzleThresholdWm2);
            Assert.Equal(1.0e-3, spec.LaserDazzleThresholdWm2);
            Assert.Equal(8.0e-7, spec.SwirBlipNoiseCoefficientWm2);
            Assert.Equal(2.0e-13, spec.NearUvBlipNoiseCoefficientWm2);
            Assert.True(spec.IfovRad > 0.0 && spec.IfovRad <= spec.ScanFovRad);
        }
    }

    [Fact]
    public void InvalidSpecsThrowArgumentOutOfRangeException()
    {
        IrSeekerSpec g1 = IrSeekerSpec.Default(IrSeekerKind.Gen1Reticle);
        IrSeekerSpec g2 = IrSeekerSpec.Default(IrSeekerKind.Gen2Rosette);
        IrSeekerSpec g3 = IrSeekerSpec.Default(IrSeekerKind.Gen3TwoColor);
        var cases = new List<(string Name, IrSeekerSpec Spec)>
        {
            ("undefined kind", g2 with { Kind = (IrSeekerKind)9 }),
            ("preferred mode from another generation", g2 with { PreferredMode = IrSeekerMode.ReticleAm }),
            ("Gen3 preferred ReticleAm", g3 with { PreferredMode = IrSeekerMode.ReticleAm }),
            ("zero NEI", g2 with { NoiseEquivalentIrradianceWm2 = 0.0 }),
            ("NaN NEI", g2 with { NoiseEquivalentIrradianceWm2 = double.NaN }),
            ("uncooled NEI better than cooled", g2 with { UncooledNoiseEquivalentIrradianceWm2 = 1.0e-11 }),
            ("zero uncooled NEI", g2 with { UncooledNoiseEquivalentIrradianceWm2 = 0.0 }),
            ("zero coolant for Gen2", g2 with { CoolantDurationS = 0.0 }),
            ("negative coolant", g1 with { CoolantDurationS = -1.0 }),
            ("negative blip coefficient", g2 with { MwirBlipNoiseCoefficientWm2 = -1.0e-10 }),
            ("NaN swir blip coefficient", g1 with { SwirBlipNoiseCoefficientWm2 = double.NaN }),
            ("zero near-UV NEI", g3 with { NearUvNoiseEquivalentIrradianceWm2 = 0.0 }),
            ("zero FOV", g2 with { FieldOfViewRad = 0.0 }),
            ("FOV above 0.5 rad", g2 with { FieldOfViewRad = 0.6 }),
            ("zero IFOV", g2 with { IfovRad = 0.0 }),
            ("negative IFOV", g2 with { IfovRad = -1.0e-3 }),
            ("NaN IFOV", g2 with { IfovRad = double.NaN }),
            ("infinite IFOV", g2 with { IfovRad = double.PositiveInfinity }),
            ("Gen2 IFOV above scan FOV", g2 with { IfovRad = 0.036 }),
            ("Gen3 IFOV above scan FOV", g3 with { IfovRad = 0.04 }),
            ("Gen1 IFOV above scan FOV", g1 with { IfovRad = 0.051 }),
            ("zero gimbal limit", g2 with { GimbalLimitRad = 0.0 }),
            ("gimbal limit above 1.5 rad", g2 with { GimbalLimitRad = 1.6 }),
            ("zero slew rate", g2 with { MaxSlewRateRadps = 0.0 }),
            ("slew rate above 2 pi", g2 with { MaxSlewRateRadps = 7.0 }),
            ("zero reticle gain", g2 with { ReticleGainRadpsPerUnit = 0.0 }),
            ("Gen2 track threshold above acquisition threshold", g2 with { TrackSnrThreshold = 6.0 }),
            ("Gen3 track threshold above acquisition threshold", g3 with { TrackSnrThreshold = 2.5 }),
            ("zero acquisition threshold", g2 with { AcquisitionSnrThreshold = 0.0 }),
            ("zero max LOS rate", g2 with { MaxLosRateRadps = 0.0 }),
            ("zero spin", g2 with { ReticleSpinHz = 0.0 }),
            ("dead zone not below linear zone", g1 with { DeadZoneRadius = 0.5 }),
            ("linear zone zero", g1 with { LinearZoneRadius = 0.0 }),
            ("zero brightness eta", g2 with { IrccmBrightnessJumpEta = 0.0 }),
            ("zero baseline tau", g2 with { IrccmBrightnessBaselineTauS = 0.0 }),
            ("baseline tau above 10 s", g2 with { IrccmBrightnessBaselineTauS = 11.0 }),
            ("negative brightness min step", g2 with { IrccmBrightnessMinStepRatio = -0.01 }),
            ("NaN brightness min step", g2 with { IrccmBrightnessMinStepRatio = double.NaN }),
            ("brightness min step above 1", g2 with { IrccmBrightnessMinStepRatio = 1.01 }),
            ("Gen3 brightness min step above 1", g3 with { IrccmBrightnessMinStepRatio = 1.5 }),
            ("zero centroid step", g2 with { IrccmCentroidStepRad = 0.0 }),
            ("centroid step above 0.5 rad", g2 with { IrccmCentroidStepRad = 0.6 }),
            ("zero coast min", g2 with { IrccmCoastMinS = 0.0 }),
            ("coast min above coast max", g2 with { IrccmCoastMinS = 1.5 }),
            ("zero coast duration", g2 with { IrccmCoastDurationS = 0.0 }),
            ("zero narrow gate", g2 with { IrccmNarrowGateRad = 0.0 }),
            ("negative coast rate decay", g2 with { IrccmCoastRateDecayPerS = -0.1 }),
            ("negative lamp tolerance", g1 with { IrccmLampFrequencyToleranceHz = -1.0 }),
            ("zero two-colour ratio threshold", g3 with { TwoColorRatioThreshold = 0.0 }),
            ("zero two-colour noise floor", g3 with { TwoColorNoiseFloorWm2 = 0.0 }),
            ("negative near-UV negative threshold", g3 with { NearUvNegativeThresholdWm2 = -1.0 }),
            ("negative daylight threshold", g3 with { NearUvDaylightThresholdWm2 = -1.0 }),
            ("sun half angle above pi", g2 with { SunExclusionHalfAngleRad = 4.0 }),
            ("zero sun dazzle threshold", g2 with { SunDazzleThresholdWm2 = 0.0 }),
            ("zero laser dazzle threshold", g2 with { LaserDazzleThresholdWm2 = 0.0 }),
        };

        foreach ((string name, IrSeekerSpec spec) in cases)
        {
            _ = name;
            Assert.Throws<ArgumentOutOfRangeException>(() => spec.Validate());
        }
    }

    [Fact]
    public void InitializeStateIsCagedAlongBodyPlusXWithFullCoolantAndNoTrack()
    {
        IrSeekerSpec g1 = IrSeekerSpec.Default(IrSeekerKind.Gen1Reticle);
        IrSeekerSpec g2 = IrSeekerSpec.Default(IrSeekerKind.Gen2Rosette);
        IrSeekerSpec g3 = IrSeekerSpec.Default(IrSeekerKind.Gen3TwoColor);
        IrSeekerState s1 = IrSeekerKernel.InitializeState(in g1);
        IrSeekerState s2 = IrSeekerKernel.InitializeState(in g2);
        IrSeekerState s3 = IrSeekerKernel.InitializeState(in g3);

        Assert.Equal(IrSeekerPhase.Searching, s1.Phase);
        Assert.Equal(IrSeekerMode.ReticleAm, s1.Mode);
        Assert.Equal(new Vec3d(1.0, 0.0, 0.0), s1.GimbalDirBody);
        Assert.Equal(0.0, s1.CoolantRemainingS);
        Assert.False(s1.CoolantExhausted);
        Assert.Equal(0u, s1.CoastTriggerCount);

        Assert.Equal(IrSeekerPhase.Searching, s2.Phase);
        Assert.Equal(IrSeekerMode.RosetteFm, s2.Mode);
        Assert.Equal(60.0, s2.CoolantRemainingS);
        Assert.False(s2.CoolantExhausted);
        Assert.Equal(IrSeekerPhase.Searching, s3.Phase);
        Assert.Equal(IrSeekerMode.TwoColorRatio, s3.Mode);
        Assert.Equal(60.0, s3.CoolantRemainingS);

        foreach (IrSeekerState s in new[] { s1, s2, s3, default })
        {
            Assert.Equal(new Vec3d(0.0, 0.0, 0.0), s.LosDirWorld);
            Assert.Equal(0.0, s.LockTimeS);
            Assert.Equal(0.0, s.PostCoastHoldS);
            Assert.Equal(0.0, s.TrackIrradianceWm2);
            Assert.Equal(0.0, s.TrackInstantIrradianceWm2);
            Assert.Equal(0.0, s.TrackSnr);
        }

        IrSeekerKernel.ValidateState(in s1, in g1);
        IrSeekerKernel.ValidateState(in s2, in g2);
        IrSeekerKernel.ValidateState(in s3, in g3);
        IrSeekerState d = default;
        IrSeekerKernel.ValidateState(in d, in g2);
    }

    [Fact]
    public void WriteStateHashIsDeterministicCoversEveryFieldAndIsFixedLength()
    {
        IrSeekerSpec g2 = IrSeekerSpec.Default(IrSeekerKind.Gen2Rosette);
        // Track a tail target long enough to fill every tracked field of the state.
        RadiantPrimitive[] prims = Tail(3000.0);
        IrSeekerState state = IrSeekerKernel.InitializeState(in g2);
        for (int i = 0; i < 24; i++)
        {
            bool tone = StepCore(in g2, in state, prims, ReadOnlySpan<DircmBeam>.Empty, NightEnv, i * Dt, out state, out _, out _);
            Assert.True(tone);
        }

        byte[] a = StateHash(in state);
        byte[] b = StateHash(in state);
        Assert.Equal(a, b);
        // Layout: 2 enum bytes + 7 vectors (7*24 = 168) + 10 doubles (80: coolant remaining, coast
        // remaining, coast elapsed, post-coast hold, TrackIrradianceWm2, TrackInstantIrradianceWm2,
        // TrackSnr, LockTimeS, SimTimeS, LastDtS) + CoolantExhausted bool (1) + TickCount ulong (8)
        // + CoastTriggerCount uint (4) = 263 bytes, including TrackInstantIrradianceWm2 (raw
        // previous-tick tracked energy for the abruptness guard).
        Assert.Equal(263, a.Length);
        Assert.True(state.TrackInstantIrradianceWm2 > 0.0);

        var variants = new List<(string Name, IrSeekerState Other)>
        {
            ("phase", state with { Phase = IrSeekerPhase.Searching }),
            ("mode", state with { Mode = IrSeekerMode.TwoColorRatio }),
            ("gimbal", state with { GimbalDirBody = new Vec3d(state.GimbalDirBody.X, state.GimbalDirBody.Y + 1e-6, state.GimbalDirBody.Z) }),
            ("los dir", state with { LosDirWorld = new Vec3d(state.LosDirWorld.X + 1e-6, state.LosDirWorld.Y, state.LosDirWorld.Z) }),
            ("los rate", state with { LosRateWorldRadps = new Vec3d(state.LosRateWorldRadps.X + 1e-6, state.LosRateWorldRadps.Y, state.LosRateWorldRadps.Z) }),
            ("centroid", state with { TrackCentroidDirBody = new Vec3d(state.TrackCentroidDirBody.X + 1e-6, state.TrackCentroidDirBody.Y, state.TrackCentroidDirBody.Z) }),
            ("centroid error", state with { LastCentroidErrorRd = new Vec3d(state.LastCentroidErrorRd.X + 1e-6, state.LastCentroidErrorRd.Y, state.LastCentroidErrorRd.Z) }),
            ("coast rate memory", state with { CoastRateMemoryWorldRadps = new Vec3d(1e-6, 0.0, 0.0) }),
            ("coast anchor", state with { CoastAnchorLosDirWorld = new Vec3d(1.0, 0.0, 1e-6) }),
            ("coolant remaining", state with { CoolantRemainingS = state.CoolantRemainingS - 0.01 }),
            ("coolant exhausted", state with { CoolantExhausted = true }),
            ("coast remaining", state with { CoastRemainingS = 0.5 }),
            ("coast elapsed", state with { CoastElapsedS = 0.01 }),
            ("post-coast hold", state with { PostCoastHoldS = 0.1 }),
            ("track irradiance", state with { TrackIrradianceWm2 = state.TrackIrradianceWm2 * 1.01 }),
            ("track instant irradiance", state with { TrackInstantIrradianceWm2 = state.TrackInstantIrradianceWm2 * 1.01 }),
            ("track snr", state with { TrackSnr = state.TrackSnr + 0.01 }),
            ("lock time", state with { LockTimeS = state.LockTimeS + 0.01 }),
            ("sim time", state with { SimTimeS = state.SimTimeS + 0.01 }),
            ("last dt", state with { LastDtS = state.LastDtS + 0.001 }),
            ("tick count", state with { TickCount = state.TickCount + 1 }),
            ("coast trigger count", state with { CoastTriggerCount = state.CoastTriggerCount + 1 }),
        };
        string baseHex = Hex(a);
        var seen = new HashSet<string>(StringComparer.Ordinal) { baseHex };
        foreach ((string name, IrSeekerState other) in variants)
        {
            _ = name;
            string hex = Hex(StateHash(in other));
            Assert.NotEqual(baseHex, hex);
            Assert.True(seen.Add(hex), "Two distinct state fields produced the same hash bytes.");
        }

        Assert.Equal(IrSeekerPhase.Locked, state.Phase);
    }

    [Fact]
    public void ValidateStateAcceptsTrackedStateAndRejectsCorruptedStates()
    {
        IrSeekerSpec g2 = IrSeekerSpec.Default(IrSeekerKind.Gen2Rosette);
        ProbeTick[] ticks = ProbeTicks(g2, Tail(3000.0), 30, NightEnv);
        IrSeekerState tracked = ticks[^1].State;
        Assert.Equal(IrSeekerPhase.Locked, tracked.Phase);
        Assert.True(tracked.LockTimeS > 0.0);
        IrSeekerKernel.ValidateState(in tracked, in g2);

        // A well-formed coasting state keeps the last Locked tick's baseline and raw
        // instantaneous energies; both must stay strictly positive until ResetTrack clears them.
        IrSeekerState coasting = tracked with
        {
            Phase = IrSeekerPhase.Coasting,
            CoastRemainingS = 0.4,
            CoastElapsedS = 0.01,
            CoastAnchorLosDirWorld = tracked.LosDirWorld,
            CoastRateMemoryWorldRadps = new Vec3d(0.01, 0.0, 0.0),
            PostCoastHoldS = 0.0,
        };
        Assert.True(coasting.TrackIrradianceWm2 > 0.0 && coasting.TrackInstantIrradianceWm2 > 0.0);
        IrSeekerKernel.ValidateState(in coasting, in g2);

        var bad = new List<(string Name, IrSeekerState State)>
        {
            ("NaN gimbal", tracked with { GimbalDirBody = new Vec3d(double.NaN, 0.0, 0.0) }),
            ("non-unit gimbal", tracked with { GimbalDirBody = new Vec3d(2.0, 0.0, 0.0) }),
            ("gimbal beyond mechanical limit", tracked with { GimbalDirBody = new Vec3d(Math.Cos(1.2), Math.Sin(1.2), 0.0) }),
            ("non-unit LOS", tracked with { LosDirWorld = new Vec3d(0.5, 0.5, 0.5) }),
            ("non-unit centroid", tracked with { TrackCentroidDirBody = new Vec3d(0.0, 2.0, 0.0) }),
            ("undefined phase", tracked with { Phase = (IrSeekerPhase)9 }),
            ("mode invalid for kind", tracked with { Mode = IrSeekerMode.TwoColorRatio }),
            ("mode None after evaluation", tracked with { Mode = IrSeekerMode.None }),
            ("NaN track irradiance", tracked with { TrackIrradianceWm2 = double.NaN }),
            ("Locked with zero tracked irradiance", tracked with { TrackIrradianceWm2 = 0.0 }),
            ("Locked below track SNR threshold", tracked with { TrackSnr = 0.5 }),
            ("Locked with coast memory", tracked with { CoastRemainingS = 0.1 }),
            ("Locked with post-coast hold above window", tracked with { PostCoastHoldS = g2.IrccmCoastMinS + 0.1 }),
            ("Locked with centroid outside IFOV", tracked with { GimbalDirBody = new Vec3d(Math.Cos(0.86), Math.Sin(0.86), 0.0) }),
            ("LockTime beyond elapsed time", tracked with { LockTimeS = tracked.SimTimeS + tracked.LastDtS + 1.0 }),
            ("negative tick time", tracked with { SimTimeS = -0.1 }),
            ("rate beyond MaxLosRateRadps", tracked with { LosRateWorldRadps = new Vec3d(10.0, 0.0, 0.0) }),
            ("centroid error outside domain", tracked with { LastCentroidErrorRd = new Vec3d(3.0, 0.0, 0.0) }),
            ("Searching carrying track memory", tracked with { Phase = IrSeekerPhase.Searching }),
            ("Coasting with zero remaining", tracked with { Phase = IrSeekerPhase.Coasting }),
            ("Coasting with zero baseline energy", coasting with { TrackIrradianceWm2 = 0.0 }),
            ("Coasting with zero raw instantaneous energy", coasting with { TrackInstantIrradianceWm2 = 0.0 }),
            ("Coasting with NaN raw instantaneous energy", coasting with { TrackInstantIrradianceWm2 = double.NaN }),
            ("Coasting with negative raw instantaneous energy", coasting with { TrackInstantIrradianceWm2 = -1.0 }),
            ("Coasting carrying post-coast hold", tracked with { Phase = IrSeekerPhase.Coasting, CoastRemainingS = 0.4, PostCoastHoldS = 0.1, CoastAnchorLosDirWorld = tracked.LosDirWorld, CoastRateMemoryWorldRadps = new Vec3d(0.01, 0.0, 0.0) }),
            ("undefined mode", tracked with { Mode = (IrSeekerMode)99 }),
        };
        foreach ((string name, IrSeekerState state) in bad)
        {
            _ = name;
            Assert.Throws<InvalidOperationException>(() => IrSeekerKernel.ValidateState(in state, in g2));
        }

        // Coolant rules: a cooled seeker that is not exhausted must have positive remaining endurance.
        IrSeekerState init = IrSeekerKernel.InitializeState(in g2);
        IrSeekerState zeroCoolant = init with { CoolantRemainingS = 0.0 };
        IrSeekerState overCoolant = init with { CoolantRemainingS = 61.0 };
        IrSeekerState exhausted = init with { CoolantRemainingS = 0.0, CoolantExhausted = true };
        Assert.Throws<InvalidOperationException>(() => IrSeekerKernel.ValidateState(in zeroCoolant, in g2));
        Assert.Throws<InvalidOperationException>(() => IrSeekerKernel.ValidateState(in overCoolant, in g2));
        IrSeekerKernel.ValidateState(in exhausted, in g2);

        IrSeekerSpec g1 = IrSeekerSpec.Default(IrSeekerKind.Gen1Reticle);
        IrSeekerState init1 = IrSeekerKernel.InitializeState(in g1);
        IrSeekerState g1WithCoolant = init1 with { CoolantRemainingS = 1.0 };
        IrSeekerState g1Exhausted = init1 with { CoolantExhausted = true };
        Assert.Throws<InvalidOperationException>(() => IrSeekerKernel.ValidateState(in g1WithCoolant, in g1));
        Assert.Throws<InvalidOperationException>(() => IrSeekerKernel.ValidateState(in g1Exhausted, in g1));
    }

    [Fact]
    public void KernelIsBlindToEmitterIdentityAndMetadata()
    {
        // Two primitive streams with identical physical values but rebuilt as completely separate objects
        // (for example the same hot spots presented as an aircraft signature versus synthetic emitters)
        // must produce bit-identical state, estimates and diagnostics tick for tick.
        IrSeekerSpec g2 = IrSeekerSpec.Default(IrSeekerKind.Gen2Rosette);
        RadiantPrimitive[] source = Tail(3000.0);
        var rebuilt = new RadiantPrimitive[source.Length];
        for (int i = 0; i < source.Length; i++)
        {
            RadiantPrimitive p = source[i];
            rebuilt[i] = new RadiantPrimitive
            {
                PositionM = new Vec3d(p.PositionM.X, p.PositionM.Y, p.PositionM.Z),
                VelocityMps = new Vec3d(123.0, -45.0, 6.0),
                RadiusM = p.RadiusM,
                ProjectedAreaM2 = p.ProjectedAreaM2,
                IsOpaqueSolid = p.IsOpaqueSolid,
                IntensitiesWsr = p.IntensitiesWsr,
            };
        }

        Assert.True(source.Length >= 1);
        ProbeTick[] a = ProbeTicks(g2, source, 25, NightEnv);
        ProbeTick[] b = ProbeTicks(g2, rebuilt, 25, NightEnv);
        for (int i = 0; i < a.Length; i++)
        {
            Assert.Equal(a[i].Tone, b[i].Tone);
            Assert.Equal(Hex(StateHash(in a[i].State)), Hex(StateHash(in b[i].State)));
            Assert.Equal(a[i].Est, b[i].Est);
            Assert.Equal(a[i].Diag, b[i].Diag);
        }

        // A single synthetic primitive with the same on-sensor irradiance direction and magnitude as the
        // aircraft's dominant hot spot is tracked exactly like that primitive alone: no emitter kind exists.
        RadiantPrimitive single = source[0];
        ProbeTick solo = ProbeStatic(g2, new[] { single }, day: false, ticks: 10);
        Assert.True(solo.Tone);
        Assert.Equal(IrSeekerMode.RosetteFm, solo.Diag.Mode);
        Assert.Equal(1, solo.Diag.PrimitivesInField);
    }

    [Fact]
    public void SteadyStateEvaluationIsZeroAllocation()
    {
        IrSeekerSpec g2 = IrSeekerSpec.Default(IrSeekerKind.Gen2Rosette);
        RadiantPrimitive[] prims = Tail(3000.0);
        IrSeekerState state = IrSeekerKernel.InitializeState(in g2);
        OpticalEnvironment env = NightEnv;

        // Build a real active physical DIRCM laser beam through DircmKernel (full-power MWIR
        // emission aimed back at this seeker), not a zero-length span or a synthetic beam
        // with only the pre-baked cued-victim irradiance. In the measured loop it is passed
        // for short windows: the in-band dazzle breaks the lock and removing it reacquires.
        var laserSpec = new DircmSpec
        {
            Kind = DircmKind.Laser,
            EmissionBands = SpectralBandMask.MwirCont,
            PowerW = 1.0,
            DivergenceRad = 0.002,
            JitterSigmaRad = 0.0,
            MaxSlewRateRadps = 1000.0,
            ModulationFrequencyHz = 0.0,
        };
        DircmState laserState = DircmKernel.InitializeState(laserSpec, 0x5EEDUL);
        var laserCue = new DircmCue
        {
            Valid = true,
            DirectionWorld = new Vec3d(-1.0, 0.0, 0.0),
            RangeM = 3000.0,
            VictimPassband = SpectralBandMask.MwirCont,
            DomeCosineAlpha = 1.0,
            CueToken = 1u,
        };
        Assert.True(DircmKernel.Evaluate(
            laserSpec,
            in laserState,
            in laserCue,
            new Vec3d(3000.0, 0.0, 5000.0),
            new Quatd(0.0, 0.0, 1.0, 0.0), // turret mount yaw pi so its local +X aims world -X at the seeker
            in env,
            0.0,
            Dt,
            out laserState,
            out DircmBeam activeBeam,
            out _));
        Assert.True(activeBeam.Valid && activeBeam.Emitting);
        Assert.True(activeBeam.PowerW > 0.0);
        var beams = new[] { activeBeam };

        // Warm up JIT and any one-time integrator initialization well outside the measured window.
        for (int i = 0; i < 80; i++)
        {
            _ = IrSeekerKernel.Evaluate(in g2, in state, prims, ReadOnlySpan<DircmBeam>.Empty, in env, SensorPos, SensorVel, IdentityBody, i * Dt, Dt, out state, out _, out _);
        }

        Assert.Equal(IrSeekerPhase.Locked, state.Phase);
        // Measure the steady tracking path (Locked), including an occasional lamp/jam beam and a loss/reacquire.
        long before = GC.GetAllocatedBytesForCurrentThread();
        int gen0Before = GC.CollectionCount(0);
        int lostTicks = 0;
        int reacquiredEdges = 0;
        bool previouslyLost = false;
        for (int i = 0; i < 400; i++)
        {
            int phase = i % 100;
            ReadOnlySpan<DircmBeam> beamSpan = phase is >= 5 and < 12 ? beams.AsSpan(0, 1) : ReadOnlySpan<DircmBeam>.Empty;
            bool tone = IrSeekerKernel.Evaluate(in g2, in state, prims, beamSpan, in env, SensorPos, SensorVel, IdentityBody, 1.0 + (i * Dt), Dt, out state, out _, out _);
            if (state.Phase == IrSeekerPhase.Lost)
            {
                lostTicks++;
                previouslyLost = true;
            }
            else if (previouslyLost && tone && state.Phase == IrSeekerPhase.Locked)
            {
                reacquiredEdges++;
                previouslyLost = false;
            }
        }

        long after = GC.GetAllocatedBytesForCurrentThread();
        int gen0After = GC.CollectionCount(0);
        Assert.Equal(0L, after - before);
        Assert.Equal(gen0Before, gen0After);
        Assert.True(lostTicks > 0, "The active full-power in-band laser windows must break lock.");
        Assert.True(reacquiredEdges > 0, "Removing the laser must allow a real loss/reacquire cycle.");
        Assert.Equal(IrSeekerPhase.Locked, state.Phase);
    }
    // =====================================================================================
    // Gen 1 reticle AM seeker
    // =====================================================================================

    [Fact]
    public void Gen1AcquisitionWindowNightDayAndHeadOnBlindness()
    {
        IrSeekerSpec g1 = IrSeekerSpec.Default(IrSeekerKind.Gen1Reticle);

        ProbeTick night4000 = ProbeStatic(g1, Tail(4000.0), day: false, ticks: 6);
        ProbeTick night5000 = ProbeStatic(g1, Tail(5000.0), day: false, ticks: 6);
        ProbeTick night5500 = ProbeStatic(g1, Tail(5500.0), day: false, ticks: 6);
        ProbeTick night6500 = ProbeStatic(g1, Tail(6500.0), day: false, ticks: 6);
        Assert.True(night4000.Tone);
        Assert.Equal(IrSeekerPhase.Locked, night4000.State.Phase);
        Assert.True(night5000.Tone);
        Assert.False(night5500.Tone);
        Assert.False(night6500.Tone);
        Assert.Equal(IrSeekerPhase.Searching, night5500.State.Phase);
        Assert.True(night5000.Diag.Snr > night5500.Diag.Snr);
        // The measured night transition lies in (5.0, 5.5] km: SNR at 5.0 km is just above 2.0 and falls below it by 5.5 km.
        Assert.InRange(night5000.Diag.Snr, 2.0, 2.4);

        ProbeTick day2500 = ProbeStatic(g1, Tail(2500.0), day: true, ticks: 6);
        ProbeTick day4000 = ProbeStatic(g1, Tail(4000.0), day: true, ticks: 6);
        ProbeTick day5500 = ProbeStatic(g1, Tail(5500.0), day: true, ticks: 6);
        Assert.True(day2500.Tone);
        Assert.False(day4000.Tone);
        Assert.False(day5500.Tone);
        Assert.True(day2500.Diag.Snr < night4000.Diag.Snr, "Daytime sky background must reduce Gen 1 SNR at comparable range.");

        // Head-on MIL M0.85 is effectively invisible in the SWIR reticle band at any relevant range:
        // the 0.999 fuselage plume occlusion leaves only a few W/sr of leaked SWIR, measured SNR
        // ~0.048 at 1 km and ~0.012 at 2 km (both far below the 2.0 acquisition threshold).
        foreach (double range in new[] { 1000.0, 2000.0 })
        {
            ProbeTick head = ProbeStatic(g1, Head(range, mach: 0.85), day: false, ticks: 10);
            Assert.False(head.Tone);
            Assert.Equal(IrSeekerPhase.Searching, head.State.Phase);
            Assert.True(head.Diag.Snr < 0.1);
        }

        // The tail-aspect night transition is bracketed by measured SNR 2.097 at 5.0 km (Locked)
        // and 1.716 at 5.5 km (Searching); daytime sky background halves the range to ~2.5 km.

        // Gen 1 never reports MWIR or two-colour diagnostics; its SWIR diagnostic is the tracked hot-source dwell.
        Assert.Equal(0.0, night4000.Diag.MwirIrradianceWm2);
        Assert.Equal(0.0, night4000.Diag.Ratio);
        Assert.Equal(0.0, night4000.Diag.NearUvContrastWm2);
        Assert.True(night4000.Diag.SwirIrradianceWm2 > 0.0);
        Assert.Equal(IrSeekerMode.ReticleAm, night4000.Diag.Mode);
        Assert.True(night4000.Diag.EffectiveNei == g1.NoiseEquivalentIrradianceWm2);
        Assert.False(night4000.Diag.IrccmCoasting);
        Assert.Equal(0u, night4000.State.CoastTriggerCount);
    }

    [Fact]
    public void Gen1MtvFlareAloneIsAcquiredInsideReticleRange()
    {
        IrSeekerSpec g1 = IrSeekerSpec.Default(IrSeekerKind.Gen1Reticle);
        foreach (double range in new[] { 2000.0, 2500.0, 3000.0 })
        {
            RadiantPrimitive flare = FlarePrim("mtv", new Vec3d(range, 0.0, 5000.0), default, 2.0);
            ProbeTick t = ProbeStatic(g1, new[] { flare }, day: false, ticks: 8);
            Assert.True(t.Tone);
            Assert.Equal(IrSeekerPhase.Locked, t.State.Phase);
            Assert.True(t.Diag.Snr >= 2.0);
            Assert.Equal(0.0, t.Diag.MwirIrradianceWm2);
        }

        RadiantPrimitive far = FlarePrim("mtv", new Vec3d(3500.0, 0.0, 5000.0), default, 2.0);
        ProbeTick tFar = ProbeStatic(g1, new[] { far }, day: false, ticks: 8);
        Assert.False(tFar.Tone);
    }

    // =====================================================================================
    // Gen 2 rosette FM seeker: ranges, cooling, IRCCM, AB tracking, lamp pull
    // =====================================================================================

    [Fact]
    public void Gen2AcquisitionWindowAllAspectNightAndDay()
    {
        IrSeekerSpec g2 = IrSeekerSpec.Default(IrSeekerKind.Gen2Rosette);
        Assert.Equal(5.5, g2.AcquisitionSnrThreshold);
        Assert.Equal(2.75, g2.TrackSnrThreshold);

        // Night head-on MIL M0.9 (all-aspect intake/nozzle MWIR): saturated at short range and
        // still Locked at 6.50 km (SNR 5.927); the first measured failure is 6.75 km (5.452).
        ProbeTick n3000 = ProbeStatic(g2, Head(3000.0), day: false);
        ProbeTick n3500 = ProbeStatic(g2, Head(3500.0), day: false);
        ProbeTick n5000 = ProbeStatic(g2, Head(5000.0), day: false);
        ProbeTick n6500 = ProbeStatic(g2, Head(6500.0), day: false);
        ProbeTick n6750 = ProbeStatic(g2, Head(6750.0), day: false);
        foreach (ProbeTick pass in new[] { n3000, n3500, n5000, n6500 })
        {
            Assert.True(pass.Tone);
            Assert.Equal(IrSeekerPhase.Locked, pass.State.Phase);
            Assert.True(pass.Diag.Snr >= g2.AcquisitionSnrThreshold, "Night head-on pass range fell below the 5.5 acquisition threshold.");
        }

        Assert.False(n6750.Tone);
        Assert.Equal(IrSeekerPhase.Searching, n6750.State.Phase);
        Assert.True(n6750.Diag.Snr < g2.AcquisitionSnrThreshold);
        Assert.True(n3000.Diag.Snr > n3500.Diag.Snr && n3500.Diag.Snr > n5000.Diag.Snr && n5000.Diag.Snr > n6500.Diag.Snr && n6500.Diag.Snr > n6750.Diag.Snr);
        // Measured night max range for the MIL front aspect is 6.50 km (SNR 31.205/22.547/10.517/5.927
        // at 3/3.5/5/6.5 km; 5.452 at the first fail 6.75 km). mwir=10.517 at 5 km.
        Assert.InRange(n6500.Diag.Snr, 5.5, 6.1);
        Assert.InRange(n6750.Diag.Snr, 5.3, 5.5);
        Assert.InRange(n5000.Diag.Snr, 10.0, 11.0);

        // Night tail-aspect MIL M0.85 (hot nozzle + skin MWIR after the SWIR-rich plume is
        // admitted by Gen 2's single-band rosette): Locked through 7.75 km (SNR 5.558), first
        // measured failure at 8.00 km (5.174). Range ordering: front 6.50 < tail 7.75 km.
        ProbeTick nTail6000 = ProbeStatic(g2, Tail(6000.0), day: false);
        ProbeTick nTail7500 = ProbeStatic(g2, Tail(7500.0), day: false);
        ProbeTick nTail7750 = ProbeStatic(g2, Tail(7750.0), day: false);
        ProbeTick nTail8000 = ProbeStatic(g2, Tail(8000.0), day: false);
        foreach (ProbeTick pass in new[] { nTail6000, nTail7500, nTail7750 })
        {
            Assert.True(pass.Tone);
            Assert.Equal(IrSeekerPhase.Locked, pass.State.Phase);
            Assert.True(pass.Diag.Snr >= g2.AcquisitionSnrThreshold);
        }

        Assert.False(nTail8000.Tone);
        Assert.Equal(IrSeekerPhase.Searching, nTail8000.State.Phase);
        Assert.True(nTail8000.Diag.Snr < g2.AcquisitionSnrThreshold);
        Assert.InRange(nTail7750.Diag.Snr, 5.5, 5.7);
        Assert.InRange(nTail8000.Diag.Snr, 5.0, 5.4);

        // Daytime sky background raises the MWIR BLIP term: MIL front max range is 5.25 km
        // (Locked at 5.00 km with SNR 6.217, Searching at 5.50 km with SNR 5.055) and MIL tail
        // max range is 6.00 km (Locked at 6.00 km with SNR 5.813, Searching at 6.50 km with 4.872).
        ProbeTick d3000 = ProbeStatic(g2, Head(3000.0), day: true);
        ProbeTick d5000 = ProbeStatic(g2, Head(5000.0), day: true);
        ProbeTick d5500 = ProbeStatic(g2, Head(5500.0), day: true);
        Assert.True(d3000.Tone);
        Assert.Equal(IrSeekerPhase.Locked, d3000.State.Phase);
        Assert.True(d5000.Tone);
        Assert.Equal(IrSeekerPhase.Locked, d5000.State.Phase);
        Assert.False(d5500.Tone);
        Assert.Equal(IrSeekerPhase.Searching, d5500.State.Phase);
        Assert.True(d5500.Diag.Snr < g2.AcquisitionSnrThreshold);
        Assert.InRange(d5000.Diag.Snr, 5.5, 6.6);
        Assert.InRange(d5500.Diag.Snr, 4.8, 5.3);

        ProbeTick dTail6000 = ProbeStatic(g2, Tail(6000.0), day: true);
        ProbeTick dTail6500 = ProbeStatic(g2, Tail(6500.0), day: true);
        Assert.True(dTail6000.Tone);
        Assert.Equal(IrSeekerPhase.Locked, dTail6000.State.Phase);
        Assert.True(dTail6000.Diag.Snr >= g2.AcquisitionSnrThreshold);
        Assert.False(dTail6500.Tone);
        Assert.Equal(IrSeekerPhase.Searching, dTail6500.State.Phase);
        Assert.True(dTail6500.Diag.Snr < g2.AcquisitionSnrThreshold);
        Assert.InRange(dTail6000.Diag.Snr, 5.5, 6.2);
        Assert.InRange(dTail6500.Diag.Snr, 4.6, 5.1);

        // SNR at the same range is always less by day: the BLIP sky term dominates the 5e-8 read floor.
        Assert.True(d3000.Diag.Snr < n3000.Diag.Snr);
        Assert.True(dTail6000.Diag.Snr < nTail6000.Diag.Snr);

        // Gen 2 uses the MWIR rosette only; every other diagnostic channel is masked to 0.0.
        Assert.Equal(IrSeekerMode.RosetteFm, n3000.Diag.Mode);
        Assert.True(n3000.Diag.MwirIrradianceWm2 > 0.0);
        Assert.Equal(0.0, n3000.Diag.SwirIrradianceWm2);
        Assert.Equal(0.0, n3000.Diag.Ratio);
        Assert.Equal(0.0, n3000.Diag.NearUvContrastWm2);
        Assert.True(n3000.Diag.TrackedIrradianceWm2 > n3000.Diag.MwirIrradianceWm2, "Tracked energy sums all admitted dwells.");
        // Snr = sumTrack / bestNoise, where bestNoise includes the BLIP sky-background term;
        // EffectiveNei reports only the read-noise floor, so Snr is bounded by sumTrack/NEI.
        Assert.True(n3000.Diag.Snr > 0.0 && n3000.Diag.Snr <= (n3000.Diag.TrackedIrradianceWm2 / n3000.Diag.EffectiveNei) + 1e-6);
    }

    [Fact]
    public void Gen2AfterburnerTailIsAcquiredFrom14To22KmAndRejectedBeyond22Km()
    {
        IrSeekerSpec g2 = IrSeekerSpec.Default(IrSeekerKind.Gen2Rosette);
        // Night Mach 0.9 full-afterburner tail (MWIR_Cont + MWIR_Plume, clean-window SWIR ~997 W/sr
        // and total MWIR ~4801 W/sr at the 5 km template). Measured SNR at 14/18/22 km is
        // 18.736 / 9.761 / 5.642, so the calibrated 14-22 km window is acquired with the 5.5 threshold.
        (double RangeM, double ExpectedSnr)[] nightPass =
        {
            (14000.0, 18.736), (18000.0, 9.761), (22000.0, 5.642),
        };
        double previousSnr = double.PositiveInfinity;
        foreach ((double range, double expected) in nightPass)
        {
            ProbeTick t = ProbeStatic(g2, Tail(range, mach: 0.9, ab: true), day: false, ticks: 10);
            Assert.True(t.Tone, "Afterburner tail should be acquired at " + range.ToString("R", CultureInfo.InvariantCulture) + " m.");
            Assert.Equal(IrSeekerPhase.Locked, t.State.Phase);
            Assert.True(t.Diag.Snr >= g2.AcquisitionSnrThreshold, "Afterburner tail at " + range.ToString("R", CultureInfo.InvariantCulture) + " m fell below the 5.5 acquisition threshold.");
            Assert.InRange(t.Diag.Snr, expected * 0.97, expected * 1.03);
            Assert.True(t.Diag.Snr < previousSnr);
            previousSnr = t.Diag.Snr;
            Assert.True(t.Diag.MwirIrradianceWm2 > 0.0);
            Assert.Equal(0.0, t.Diag.SwirIrradianceWm2);
        }

        // No overshoot past 22 km: the threshold crossing is bracketed by Locked at 22.00 km
        // (SNR 5.642) and Searching at 22.25 km (5.466); every longer range stays below 5.5.
        (double RangeM, double ExpectedSnr)[] nightFail =
        {
            (22250.0, 5.466), (22500.0, 5.297), (23000.0, 4.978), (26000.0, 3.496), (30000.0, 2.277), (40000.0, 0.903),
        };
        foreach ((double range, double expected) in nightFail)
        {
            ProbeTick t = ProbeStatic(g2, Tail(range, mach: 0.9, ab: true), day: false, ticks: 10);
            Assert.False(t.Tone, "Afterburner tail must not be acquired at " + range.ToString("R", CultureInfo.InvariantCulture) + " m.");
            Assert.Equal(IrSeekerPhase.Searching, t.State.Phase);
            Assert.True(t.Diag.Snr < g2.AcquisitionSnrThreshold);
            Assert.InRange(t.Diag.Snr, expected * 0.97, expected * 1.03);
        }

        // Daytime sky background raises the BLIP term: day max range is 18.50 km (Locked at
        // 18.50 km with SNR 5.520; first measured failure at 18.75 km with 5.325).
        ProbeTick day18500 = ProbeStatic(g2, Tail(18500.0, mach: 0.9, ab: true), day: true, ticks: 10);
        Assert.True(day18500.Tone);
        Assert.Equal(IrSeekerPhase.Locked, day18500.State.Phase);
        Assert.InRange(day18500.Diag.Snr, 5.5, 5.7);
        ProbeTick day18750 = ProbeStatic(g2, Tail(18750.0, mach: 0.9, ab: true), day: true, ticks: 10);
        Assert.False(day18750.Tone);
        Assert.Equal(IrSeekerPhase.Searching, day18750.State.Phase);
        Assert.True(day18750.Diag.Snr < g2.AcquisitionSnrThreshold);
        Assert.InRange(day18750.Diag.Snr, 5.2, 5.45);
        foreach (double range in new[] { 19000.0, 22000.0, 26000.0 })
        {
            ProbeTick far = ProbeStatic(g2, Tail(range, mach: 0.9, ab: true), day: true, ticks: 10);
            Assert.False(far.Tone);
            Assert.Equal(IrSeekerPhase.Searching, far.State.Phase);
            Assert.True(far.Diag.Snr < g2.AcquisitionSnrThreshold);
        }

        Assert.True(day18500.Diag.Snr < nightPass[1].ExpectedSnr || day18500.Diag.Snr < 11.402, "Daytime AB SNR at 18.5 km is below night SNR at 14 km.");
    }

    [Fact]
    public void Gen2CoolantExhaustionCollapsesEffectiveNeiAndBreaksLock()
    {
        IrSeekerSpec g2 = IrSeekerSpec.Default(IrSeekerKind.Gen2Rosette);
        IrSeekerSpec shortCool = g2 with { CoolantDurationS = 0.3 };
        RadiantPrimitive[] prims = Head(4000.0);
        ProbeTick[] ticks = ProbeTicks(shortCool, prims, 40, NightEnv);

        Assert.True(ticks[0].Tone);
        Assert.Equal(IrSeekerPhase.Locked, ticks[0].State.Phase);
        // Cooled read-noise floor is the calibrated 5e-8 W/m^2 (Gen 2), not the old 1e-10.
        Assert.Equal(5.0e-8, g2.NoiseEquivalentIrradianceWm2);
        Assert.Equal(g2.NoiseEquivalentIrradianceWm2, ticks[0].Diag.EffectiveNei);
        Assert.False(ticks[0].State.CoolantExhausted);
        Assert.True(ticks[0].State.CoolantRemainingS >= 0.3 - Dt - 1e-12);
        // Head-on MIL M0.9 at 4 km: measured SNR 16.980 (ticks 0..28 all identical).
        Assert.InRange(ticks[0].Diag.Snr, 16.5, 17.5);

        // Before exhaustion the cooler runs down by dt each tick while the state stays valid.
        for (int i = 0; i < 29; i++)
        {
            Assert.True(ticks[i].Tone);
            Assert.Equal(IrSeekerPhase.Locked, ticks[i].State.Phase);
            Assert.False(ticks[i].State.CoolantExhausted);
            Assert.Equal(g2.NoiseEquivalentIrradianceWm2, ticks[i].Diag.EffectiveNei);
            IrSeekerKernel.ValidateState(in ticks[i].State, in shortCool);
        }

        // At t = 0.29 s the bottle is empty: the read-noise floor jumps 400x from 5e-8 to 2e-5 W/m^2,
        // the measured SNR collapses from 16.980 to 0.449 and the track is declared Lost in the same tick.
        ProbeTick exhausted = ticks[29];
        Assert.True(exhausted.State.CoolantExhausted);
        Assert.Equal(0.0, exhausted.State.CoolantRemainingS);
        Assert.Equal(2.0e-5, g2.UncooledNoiseEquivalentIrradianceWm2);
        Assert.Equal(g2.UncooledNoiseEquivalentIrradianceWm2, exhausted.Diag.EffectiveNei);
        Assert.Equal(400.0, exhausted.Diag.EffectiveNei / ticks[0].Diag.EffectiveNei, 9);
        Assert.False(exhausted.Tone);
        Assert.Equal(IrSeekerPhase.Lost, exhausted.State.Phase);
        Assert.InRange(exhausted.Diag.Snr, 0.35, 0.55);
        Assert.True(ticks[0].Diag.Snr > 30.0 * exhausted.Diag.Snr, "Coolant exhaustion must collapse SNR by more than 30x.");
        Assert.True(exhausted.Diag.MwirIrradianceWm2 == ticks[0].Diag.MwirIrradianceWm2, "The target irradiance is unchanged by cooler exhaustion.");
        Assert.Equal(0.0, exhausted.State.TrackIrradianceWm2);
        Assert.Equal(0.0, exhausted.State.TrackSnr);
        Assert.Equal(0.0, exhausted.State.TrackCentroidDirBody.X);
        Assert.Equal(0.0, exhausted.State.LosDirWorld.X);
        Assert.True(exhausted.Diag.MwirIrradianceWm2 > 0.0, "The target is still radiometrically present when the uncooled detector loses it.");

        for (int i = 30; i < 40; i++)
        {
            Assert.False(ticks[i].Tone);
            Assert.Equal(IrSeekerPhase.Lost, ticks[i].State.Phase);
            Assert.True(ticks[i].State.CoolantExhausted);
            Assert.Equal(g2.UncooledNoiseEquivalentIrradianceWm2, ticks[i].Diag.EffectiveNei);
            IrSeekerKernel.ValidateState(in ticks[i].State, in shortCool);
        }

        // Coolant bottle bookkeeping: the state never draws below zero or above the initial duration.
        IrSeekerState coolantState = IrSeekerKernel.InitializeState(in shortCool);
        Assert.Equal(0.3, coolantState.CoolantRemainingS);
        for (int i = 0; i < 40; i++)
        {
            _ = IrSeekerKernel.Evaluate(in shortCool, in coolantState, prims, ReadOnlySpan<DircmBeam>.Empty, NightEnv, SensorPos, SensorVel, IdentityBody, i * Dt, Dt, out coolantState, out _, out _);
            Assert.InRange(coolantState.CoolantRemainingS, 0.0, 0.3);
        }

        Assert.True(coolantState.CoolantExhausted);
    }

    // ------------------------------------------------------------------ DIRCM lamp pull and laser dazzle

    private static SpectralBandValues Bands(params (SpectralBand Band, double Value)[] values)
    {
        SpectralBandValues bands = default;
        foreach ((SpectralBand band, double value) in values)
        {
            bands[(int)band] = value;
        }

        return bands;
    }

    /// <summary>
    /// Builds a real physical emitter beam whose per-receiver link at the fixed test sensor is
    /// exactly <paramref name="onDomeBands"/>. The kernel no longer trusts the cued-victim
    /// <see cref="DircmBeam.OnDomeIrradianceWm2"/> diagnostic: it evaluates the emitted power,
    /// divergence cone, actual range, front-dome transmission and optical path itself. This
    /// helper back-solves the authored power from a unit-power receiver-link probe so the
    /// synthetic kernel fixtures keep their documented on-dome irradiance values while
    /// exercising the same physical path as DircmKernel.Evaluate output. All bands in a probe
    /// must request the same irradiance because authored power is split equally across bands.
    /// </summary>
    private static DircmBeam PhysicalBeam(
        DircmKind kind,
        Vec3d originM,
        Vec3d directionWorld,
        SpectralBandValues onDomeBands,
        double frequencyHz,
        bool modulated,
        double phaseOffsetRad)
    {
        const double DivergenceRad = 0.002;
        SpectralBandMask mask = SpectralBandMask.None;
        int bandCount = 0;
        double requested = 0.0;
        for (int bandIndex = 0; bandIndex < SpectralBands.Count; bandIndex++)
        {
            double value = onDomeBands[bandIndex];
            if (value > 0.0)
            {
                if (bandCount == 0)
                {
                    requested = value;
                }
                else
                {
                    Assert.Equal(requested, value, 12);
                }

                mask |= (SpectralBandMask)(1 << bandIndex);
                bandCount++;
            }
        }

        Assert.True(bandCount > 0, "A physical synthetic test beam must emit at least one band.");
        var probe = new DircmBeam
        {
            Valid = true,
            Emitting = true,
            Kind = kind,
            OriginM = originM,
            DirectionWorld = directionWorld,
            RangeM = 3000.0,
            OnDomeIrradianceWm2 = onDomeBands,
            EmissionBands = mask,
            PowerW = bandCount,
            DivergenceRad = DivergenceRad,
            ModulatedAtReticle = modulated,
            ModulationFrequencyHz = frequencyHz,
            ModulationPhaseOffsetRad = phaseOffsetRad,
        };
        Assert.True(
            DircmKernel.EvaluateReceiverLink(in probe, SensorPos, IdentityBody, NightEnv, out DircmReceiverLink unitLink),
            "The synthetic test beam must geometrically/path-wise illuminate the fixed test sensor.");
        double unitBand = 0.0;
        for (int bandIndex = 0; bandIndex < SpectralBands.Count; bandIndex++)
        {
            if ((mask & (SpectralBandMask)(1 << bandIndex)) != 0)
            {
                unitBand = unitLink.OnDomeIrradianceWm2[bandIndex];
                break;
            }
        }

        Assert.True(unitBand > 0.0, "The unit-power receiver link must deliver positive in-band irradiance.");
        return probe with { PowerW = bandCount * requested / unitBand };
    }

    // The physical DIRCM default phase is pi; with phase 0 the reticle term becomes a
    // restoring vector around an on-axis lamp instead of a destabilizing pull.
    private static DircmBeam LampBeam(Vec3d originM, Vec3d directionWorld, double frequencyHz, SpectralBandValues bands, bool modulated = true)
        => PhysicalBeam(
            DircmKind.ArcLamp,
            originM,
            directionWorld,
            bands,
            frequencyHz,
            modulated,
            Math.PI);

    private static DircmBeam LaserBeam(Vec3d originM, Vec3d directionWorld, SpectralBandValues bands)
        => PhysicalBeam(DircmKind.Laser, originM, directionWorld, bands, 0.0, modulated: false, phaseOffsetRad: 0.0);

    private static DircmBeam[] BeamsFrom(int firstTick, int ticks, DircmBeam beam)
    {
        var arr = new DircmBeam[ticks];
        for (int i = firstTick; i < ticks; i++)
        {
            arr[i] = beam;
        }

        return arr;
    }

    [Fact]
    public void Gen1ReticleLampAtSpinFrequencyPullsTheSeekerOffTargetAndBreaksLock()
    {
        IrSeekerSpec g1 = IrSeekerSpec.Default(IrSeekerKind.Gen1Reticle);
        RadiantPrimitive[] prims = Tail(3000.0);
        const int ticks = 70;
        const int firstBeam = 20;
        ProbeTick[] baseline = ProbeTicks(g1, prims, ticks, NightEnv);
        Assert.True(baseline[^1].Tone);
        Assert.Equal(IrSeekerPhase.Locked, baseline[^1].State.Phase);

        // Arc lamp on the target, modulated at the 100 Hz reticle spin, SWIR in-band 1e-3 W/m^2 on the dome.
        SpectralBandValues swirLamp = Bands((SpectralBand.Swir, 1.0e-3));
        DircmBeam onFreq = LampBeam(new Vec3d(3000.0, 0.0, 5000.0), new Vec3d(-1.0, 0.0, 0.0), 100.0, swirLamp);
        ProbeTick[] pulled = ProbeTicks(g1, prims, ticks, NightEnv, BeamsFrom(firstBeam, ticks, onFreq));

        for (int i = 0; i < firstBeam; i++)
        {
            Assert.True(pulled[i].Tone);
            Assert.Equal(0.0, pulled[i].Diag.LampPullIrradianceWm2);
            Assert.Equal(0.0, pulled[i].Diag.JamIrradianceWm2);
            Assert.Equal(Hex(StateHash(in baseline[i].State)), Hex(StateHash(in pulled[i].State)));
        }

        ProbeTick first = pulled[firstBeam];
        Assert.True(first.Diag.LampPullIrradianceWm2 > 0.99e-3);
        Assert.Equal(1.0e-3, first.Diag.JamIrradianceWm2, 12);
        Assert.True(first.Diag.LampPullIrradianceWm2 <= first.Diag.JamIrradianceWm2 + 1e-15);
        Assert.False(first.Diag.Dazzled, "An arc lamp is not a dazzle laser regardless of irradiance.");

        bool sawLost = false;
        for (int i = firstBeam; i < ticks; i++)
        {
            Assert.False(pulled[i].Diag.Dazzled);
            if (!pulled[i].Tone && pulled[i].State.Phase == IrSeekerPhase.Lost)
            {
                // Once the lock is declared lost the seeker is no longer tracking the
                // reticle-coupled target; pull is only meaningful while it still has a tone.
                sawLost = true;
                Assert.Equal(0.0, pulled[i].State.TrackIrradianceWm2);
                Assert.Equal(0.0, pulled[i].State.LockTimeS);
            }
            else
            {
                Assert.True(pulled[i].Diag.LampPullIrradianceWm2 > 0.99e-3);
            }
        }

        Assert.True(sawLost, "A reticle-frequency lamp on the target must break the Gen 1 lock.");
        Assert.False(pulled[^1].Tone);
        Assert.Equal(IrSeekerPhase.Lost, pulled[^1].State.Phase);
        Assert.True(Hex(StateHash(in pulled[^1].State)) != Hex(StateHash(in baseline[^1].State)));

        // Off-frequency lamp (50 Hz, more than the 2 Hz tolerance away from the 100 Hz spin) is ignored by
        // the AM reticle: the seeker state is record-identical to the lamp-off run tick for tick, while the
        // on-dome jam irradiance is still reported.
        DircmBeam offFreq = LampBeam(new Vec3d(3000.0, 0.0, 5000.0), new Vec3d(-1.0, 0.0, 0.0), 50.0, swirLamp);
        ProbeTick[] off = ProbeTicks(g1, prims, ticks, NightEnv, BeamsFrom(firstBeam, ticks, offFreq));
        for (int i = 0; i < ticks; i++)
        {
            Assert.Equal(baseline[i].Tone, off[i].Tone);
            Assert.Equal(baseline[i].State, off[i].State);
            // The band-limited jam diagnostic reports the valid on-dome beam only from the
            // tick it is present; the lamp vector stays zero because the off-frequency lamp
            // is outside the reticle-spin tolerance.
            IrSeekerDiagnostics expected = i < firstBeam
                ? baseline[i].Diag
                : baseline[i].Diag with { JamIrradianceWm2 = 1.0e-3 };
            Assert.Equal(expected, off[i].Diag);
            Assert.Equal(0.0, off[i].Diag.LampPullIrradianceWm2);
        }

        // Tolerance boundary: spin +/- 1.75 Hz still pulls (lock breaks); spin +/- 3 Hz does not.
        DircmBeam nearPlus = LampBeam(new Vec3d(3000.0, 0.0, 5000.0), new Vec3d(-1.0, 0.0, 0.0), 101.75, swirLamp);
        ProbeTick[] near = ProbeTicks(g1, prims, ticks, NightEnv, BeamsFrom(firstBeam, ticks, nearPlus));
        Assert.False(near[^1].Tone);
        Assert.Equal(IrSeekerPhase.Lost, near[^1].State.Phase);
        Assert.True(near[firstBeam].Diag.LampPullIrradianceWm2 > 0.99e-3);

        DircmBeam farMinus = LampBeam(new Vec3d(3000.0, 0.0, 5000.0), new Vec3d(-1.0, 0.0, 0.0), 97.0, swirLamp);
        ProbeTick[] far = ProbeTicks(g1, prims, ticks, NightEnv, BeamsFrom(firstBeam, ticks, farMinus));
        Assert.True(far[^1].Tone);
        Assert.Equal(IrSeekerPhase.Locked, far[^1].State.Phase);
        for (int i = 0; i < ticks; i++)
        {
            Assert.Equal(baseline[i].State, far[i].State);
            Assert.Equal(0.0, far[i].Diag.LampPullIrradianceWm2);
        }
    }

    [Fact]
    public void Gen1UnmodulatedWrongBandAndOutOfFieldLampsDoNotPull()
    {
        IrSeekerSpec g1 = IrSeekerSpec.Default(IrSeekerKind.Gen1Reticle);
        RadiantPrimitive[] prims = Tail(3000.0);
        const int ticks = 60;
        const int firstBeam = 20;
        ProbeTick[] baseline = ProbeTicks(g1, prims, ticks, NightEnv);

        // (a) Modulated flag cleared on an otherwise identical in-band arc lamp: no pull vector.
        DircmBeam unmodulated = LampBeam(new Vec3d(3000.0, 0.0, 5000.0), new Vec3d(-1.0, 0.0, 0.0), 100.0, Bands((SpectralBand.Swir, 1.0e-3)), modulated: false);
        ProbeTick[] unmod = ProbeTicks(g1, prims, ticks, NightEnv, BeamsFrom(firstBeam, ticks, unmodulated));
        for (int i = 0; i < ticks; i++)
        {
            Assert.Equal(baseline[i].State, unmod[i].State);
            Assert.Equal(0.0, unmod[i].Diag.LampPullIrradianceWm2);
            if (i < firstBeam)
            {
                Assert.Equal(0.0, unmod[i].Diag.JamIrradianceWm2, 12);
            }
            else
            {
                Assert.Equal(1.0e-3, unmod[i].Diag.JamIrradianceWm2, 12);
            }
        }

        Assert.Equal(IrSeekerPhase.Locked, unmod[^1].State.Phase);

        // (b) In-band but zero on-dome SWIR: no pull and no jam.
        DircmBeam zeroBand = LampBeam(new Vec3d(3000.0, 0.0, 5000.0), new Vec3d(-1.0, 0.0, 0.0), 100.0, Bands((SpectralBand.MwirCont, 1.0e-3)));
        ProbeTick[] zero = ProbeTicks(g1, prims, ticks, NightEnv, BeamsFrom(firstBeam, ticks, zeroBand));
        for (int i = 0; i < ticks; i++)
        {
            Assert.Equal(baseline[i].State, zero[i].State);
            Assert.Equal(baseline[i].Diag, zero[i].Diag);
        }

        // (c) In-band, modulated, but the lamp sits outside the seeker field of view (35 deg off boresight
        // in azimuth): the apparent lamp direction is outside the FOV so there is no pull vector. The beam
        // is still valid on the dome, so JamIrradianceWm2 reports it.
        double offAxis = 35.0 * Pi / 180.0;
        var outside = new Vec3d(3000.0 * Math.Cos(offAxis), 3000.0 * Math.Sin(offAxis), 5000.0);
        DircmBeam outOfField = LampBeam(outside, new Vec3d(-Math.Cos(offAxis), -Math.Sin(offAxis), 0.0), 100.0, Bands((SpectralBand.Swir, 1.0e-3)));
        ProbeTick[] outsideTicks = ProbeTicks(g1, prims, ticks, NightEnv, BeamsFrom(firstBeam, ticks, outOfField));
        for (int i = 0; i < ticks; i++)
        {
            Assert.Equal(baseline[i].State, outsideTicks[i].State);
            Assert.Equal(0.0, outsideTicks[i].Diag.LampPullIrradianceWm2);
            if (i < firstBeam)
            {
                Assert.Equal(0.0, outsideTicks[i].Diag.JamIrradianceWm2, 12);
            }
            else
            {
                Assert.Equal(1.0e-3, outsideTicks[i].Diag.JamIrradianceWm2, 12);
            }
        }
    }

    [Fact]
    public void Gen2RosetteLampAtSpinFrequencyPullsAndBreaksLockWhileOffFrequencyIsIgnored()
    {
        IrSeekerSpec g2 = IrSeekerSpec.Default(IrSeekerKind.Gen2Rosette);
        RadiantPrimitive[] prims = Tail(6000.0, mach: 0.85, ab: false);
        const int ticks = 70;
        const int firstBeam = 20;
        ProbeTick[] baseline = ProbeTicks(g2, prims, ticks, NightEnv);
        Assert.True(baseline[^1].Tone);
        Assert.Equal(IrSeekerPhase.Locked, baseline[^1].State.Phase);

        SpectralBandValues mwirLamp = Bands((SpectralBand.MwirCont, 1.0e-3));
        DircmBeam onFreq = LampBeam(new Vec3d(6000.0, 0.0, 5000.0), new Vec3d(-1.0, 0.0, 0.0), 275.0, mwirLamp);
        ProbeTick[] pulled = ProbeTicks(g2, prims, ticks, NightEnv, BeamsFrom(firstBeam, ticks, onFreq));

        for (int i = 0; i < firstBeam; i++)
        {
            Assert.Equal(Hex(StateHash(in baseline[i].State)), Hex(StateHash(in pulled[i].State)));
            Assert.Equal(0.0, pulled[i].Diag.LampPullIrradianceWm2);
        }

        Assert.True(pulled[firstBeam].Diag.LampPullIrradianceWm2 > 0.99e-3);
        Assert.Equal(1.0e-3, pulled[firstBeam].Diag.JamIrradianceWm2, 12);
        Assert.False(pulled[firstBeam].Diag.Dazzled);
        bool sawLost = false;
        for (int i = firstBeam; i < ticks; i++)
        {
            if (!pulled[i].Tone && pulled[i].State.Phase == IrSeekerPhase.Lost)
            {
                sawLost = true;
            }
        }

        Assert.True(sawLost, "A 275 Hz lamp on the target must break the Gen 2 rosette lock.");
        Assert.False(pulled[^1].Tone);
        Assert.Equal(IrSeekerPhase.Lost, pulled[^1].State.Phase);

        // Off-frequency (137.5 Hz, half the 275 Hz spin): no pull vector, state identical to no-beam.
        DircmBeam offFreq = LampBeam(new Vec3d(6000.0, 0.0, 5000.0), new Vec3d(-1.0, 0.0, 0.0), 137.5, mwirLamp);
        ProbeTick[] off = ProbeTicks(g2, prims, ticks, NightEnv, BeamsFrom(firstBeam, ticks, offFreq));
        for (int i = 0; i < ticks; i++)
        {
            Assert.Equal(baseline[i].Tone, off[i].Tone);
            Assert.Equal(baseline[i].State, off[i].State);
            // The band-limited jam diagnostic reports the valid on-dome beam only from the
            // tick it is present; the lamp vector stays zero because the off-frequency lamp
            // is outside the reticle-spin tolerance.
            IrSeekerDiagnostics expected = i < firstBeam
                ? baseline[i].Diag
                : baseline[i].Diag with { JamIrradianceWm2 = 1.0e-3 };
            Assert.Equal(expected, off[i].Diag);
            Assert.Equal(0.0, off[i].Diag.LampPullIrradianceWm2);
        }

        // Lwir-band lamp energy is out of band for the Gen 2 MWIR detector: no jam, no pull, identical diagnostics.
        DircmBeam lwirLamp = LampBeam(new Vec3d(6000.0, 0.0, 5000.0), new Vec3d(-1.0, 0.0, 0.0), 275.0, Bands((SpectralBand.Lwir, 1.0e-1)));
        ProbeTick[] lwir = ProbeTicks(g2, prims, ticks, NightEnv, BeamsFrom(firstBeam, ticks, lwirLamp));
        for (int i = 0; i < ticks; i++)
        {
            Assert.Equal(baseline[i].State, lwir[i].State);
            Assert.Equal(baseline[i].Diag, lwir[i].Diag);
        }
    }

    [Fact]
    public void InBandDazzleLaserBreaksLockAcrossGenerationsAndSubThresholdLaserCollapsesTheGen3Ratio()
    {
        const int ticks = 40;
        const int firstBeam = 15;
        Vec3d origin = new(4000.0, 0.0, 5000.0);
        var targetDir = new Vec3d(-1.0, 0.0, 0.0);

        var onBand = new (IrSeekerSpec Spec, SpectralBandValues Bands, string Label)[]
        {
            (IrSeekerSpec.Default(IrSeekerKind.Gen1Reticle), Bands((SpectralBand.Swir, 2.0e-3)), "Gen1 SWIR"),
            (IrSeekerSpec.Default(IrSeekerKind.Gen2Rosette), Bands((SpectralBand.MwirCont, 2.0e-3)), "Gen2 MWIR"),
            (IrSeekerSpec.Default(IrSeekerKind.Gen3TwoColor), Bands((SpectralBand.Swir, 2.0e-3)), "Gen3 ratio SWIR"),
        };
        foreach ((IrSeekerSpec spec, SpectralBandValues bands, string label) in onBand)
        {
            _ = label;
            RadiantPrimitive[] prims = Tail(4000.0);
            ProbeTick[] baseline = ProbeTicks(spec, prims, ticks, NightEnv);
            Assert.True(baseline[firstBeam - 1].Tone);
            Assert.Equal(IrSeekerPhase.Locked, baseline[firstBeam - 1].State.Phase);

            DircmBeam laser = LaserBeam(origin, targetDir, bands);
            ProbeTick[] hit = ProbeTicks(spec, prims, ticks, NightEnv, BeamsFrom(firstBeam, ticks, laser));
            for (int i = 0; i < firstBeam; i++)
            {
                Assert.True(hit[i].Tone);
                Assert.False(hit[i].Diag.Dazzled);
                Assert.Equal(0.0, hit[i].Diag.JamIrradianceWm2);
            }

            ProbeTick first = hit[firstBeam];
            Assert.True(first.Diag.Dazzled, "In-band laser at 2e-3 W/m^2 must dazzle.");
            Assert.Equal(2.0e-3, first.Diag.JamIrradianceWm2, 12);
            Assert.Equal(0.0, first.Diag.LampPullIrradianceWm2);
            Assert.False(first.Tone);
            Assert.Equal(IrSeekerPhase.Lost, first.State.Phase);
            Assert.Equal(0.0, first.State.TrackIrradianceWm2);
            Assert.Equal(0.0, first.State.TrackSnr);
            Assert.Equal(0.0, first.State.LockTimeS);
            Assert.False(first.Est.Valid);

            for (int i = firstBeam; i < ticks; i++)
            {
                Assert.True(hit[i].Diag.Dazzled);
                Assert.False(hit[i].Tone);
                Assert.True(hit[i].State.Phase is IrSeekerPhase.Lost or IrSeekerPhase.Searching);
                Assert.Equal(0.0, hit[i].State.TrackIrradianceWm2);
                Assert.Equal(0.0, hit[i].State.LosDirWorld.X);
                IrSeekerKernel.ValidateState(in hit[i].State, in spec);
            }
        }

        // Sub-dazzle SWIR laser on the Gen 3 two-colour seeker: below the 1e-3 W/m^2 saturation threshold
        // the detector is not declared dazzled, but the extra SWIR energy collapses MWIR/SWIR below the
        // 1.5 admission ratio, so every target dwell is rejected and the lock still breaks.
        IrSeekerSpec g3 = IrSeekerSpec.Default(IrSeekerKind.Gen3TwoColor);
        RadiantPrimitive[] g3Prims = Tail(4000.0);
        ProbeTick[] g3Baseline = ProbeTicks(g3, g3Prims, 30, NightEnv);
        ProbeTick g3Base = g3Baseline[19];
        Assert.True(g3Base.Tone);
        Assert.Equal(IrSeekerPhase.Locked, g3Base.State.Phase);
        Assert.True(g3Base.Diag.Ratio > 1.5);

        DircmBeam weakSwir = LaserBeam(origin, targetDir, Bands((SpectralBand.Swir, 1.0e-4)));
        ProbeTick[] weak = ProbeTicks(g3, g3Prims, 30, NightEnv, BeamsFrom(15, 30, weakSwir));
        for (int i = 0; i < 15; i++)
        {
            Assert.True(weak[i].Tone);
            // Before the weak laser switches on the seeker history must be bit-identical to
            // the no-laser run, not merely tone-equivalent.
            Assert.Equal(Hex(StateHash(in g3Baseline[i].State)), Hex(StateHash(in weak[i].State)));
            Assert.Equal(g3Baseline[i].Diag, weak[i].Diag);
            Assert.True(weak[i].Diag.Ratio > 1.5);
            Assert.False(weak[i].Diag.Dazzled);
        }

        ProbeTick firstWeak = weak[15];
        Assert.False(firstWeak.Diag.Dazzled);
        Assert.Equal(1.0e-4, firstWeak.Diag.JamIrradianceWm2, 12);
        Assert.False(firstWeak.Tone);
        Assert.Equal(IrSeekerPhase.Lost, firstWeak.State.Phase);
        // For a fully rejected frame Diag.Ratio is not the rejected dwell's ratio; the
        // rejection counter and zero tracked energy carry that fact instead.
        Assert.True(firstWeak.Diag.SpectralRejectedPrimitives >= 1);
        Assert.Equal(0.0, firstWeak.Diag.TrackedIrradianceWm2);
        Assert.True(firstWeak.Diag.MwirIrradianceWm2 > 0.0);
        for (int i = 15; i < 30; i++)
        {
            Assert.False(weak[i].Diag.Dazzled);
            Assert.False(weak[i].Tone);
            Assert.True(weak[i].State.Phase is IrSeekerPhase.Lost or IrSeekerPhase.Searching);
        }
    }

    // ------------------------------------------------------------------ sun exclusion

    [Fact]
    public void SunInsideExclusionConeRefusesAcquisitionAndBreaksAnExistingLock()
    {
        IrSeekerSpec g2 = IrSeekerSpec.Default(IrSeekerKind.Gen2Rosette);
        RadiantPrimitive[] prims = Tail(3000.0);
        var nearSun = new Vec3d(Math.Cos(10.0 * Pi / 180.0), Math.Sin(10.0 * Pi / 180.0), 0.0);
        var farSun = new Vec3d(Math.Cos(20.0 * Pi / 180.0), Math.Sin(20.0 * Pi / 180.0), 0.0);
        var sideSun = new Vec3d(0.2, 0.95, 0.25);
        // Sun slightly above the horizon so the environment in-band solar irradiance (z > 0) applies.
        var nearAboveHorizon = new Vec3d(Math.Cos(10.0 * Pi / 180.0), Math.Sin(10.0 * Pi / 180.0), 0.17);
        nearAboveHorizon = Normalize(nearAboveHorizon);

        // 1. Boresight within the 15 deg exclusion cone of a bright daytime sun: acquisition is refused.
        var envInCone = new OpticalEnvironment { Atmosphere = NightEnv.Atmosphere, SunDirectionWorld = nearAboveHorizon };
        ProbeTick[] refused = ProbeTicks(g2, prims, 40, envInCone);
        foreach (ProbeTick t in refused)
        {
            Assert.False(t.Tone);
            Assert.True(t.Diag.SunExcluded);
            Assert.Equal(IrSeekerPhase.Searching, t.State.Phase);
            Assert.Equal(0.0, t.State.TrackIrradianceWm2);
            Assert.Equal(0.0, t.State.LosDirWorld.X);
            Assert.Equal(0.0, t.Diag.LampPullIrradianceWm2);
            Assert.False(t.Diag.Dazzled);
            IrSeekerKernel.ValidateState(in t.State, in g2);
        }

        // 2. Sun 20 deg off boresight (outside the 15 deg cone): normal acquisition.
        var envOutCone = new OpticalEnvironment { Atmosphere = NightEnv.Atmosphere, SunDirectionWorld = Normalize(new Vec3d(Math.Cos(20.0 * Pi / 180.0), Math.Sin(20.0 * Pi / 180.0), 0.1)) };
        ProbeTick outTick = ProbeTicks(g2, prims, 12, envOutCone)[11];
        Assert.True(outTick.Tone);
        Assert.False(outTick.Diag.SunExcluded);
        Assert.Equal(IrSeekerPhase.Locked, outTick.State.Phase);

        // 3. Sun in cone but with zero in-band solar irradiance and no bright in-FOV emitter near the sun:
        //    no exclusion. (This also guards the env-irradiance threshold branch.)
        var envDarkSun = new OpticalEnvironment
        {
            Atmosphere = NightEnv.Atmosphere,
            SunDirectionWorld = nearAboveHorizon,
            SunUvcIrradianceWm2 = 0.0,
            SunNearUvIrradianceWm2 = 0.0,
            SunSwirIrradianceWm2 = 0.0,
            SunMwirContIrradianceWm2 = 0.0,
            SunMwirPlumeIrradianceWm2 = 0.0,
            SunLwirIrradianceWm2 = 0.0,
        };
        ProbeTick darkSun = ProbeTicks(g2, prims, 12, envDarkSun)[11];
        Assert.False(darkSun.Diag.SunExcluded);
        Assert.True(darkSun.Tone);
        Assert.Equal(IrSeekerPhase.Locked, darkSun.State.Phase);

        // 4. Lock first under a benign sun, then the sun swings into the exclusion cone: lock breaks cleanly.
        IrSeekerState state = IrSeekerKernel.InitializeState(in g2);
        var envFar = new OpticalEnvironment { Atmosphere = NightEnv.Atmosphere, SunDirectionWorld = sideSun };
        for (int i = 0; i < 20; i++)
        {
            bool tone = IrSeekerKernel.Evaluate(in g2, in state, prims, ReadOnlySpan<DircmBeam>.Empty, envFar, SensorPos, SensorVel, IdentityBody, i * Dt, Dt, out state, out _, out _);
            Assert.True(tone);
        }

        Assert.Equal(IrSeekerPhase.Locked, state.Phase);
        bool brokeTone = IrSeekerKernel.Evaluate(in g2, in state, prims, ReadOnlySpan<DircmBeam>.Empty, envInCone, SensorPos, SensorVel, IdentityBody, 0.20, Dt, out state, out OrdnanceTrackEstimate brokenEst, out IrSeekerDiagnostics brokenDiag);
        Assert.False(brokeTone);
        Assert.True(brokenDiag.SunExcluded);
        Assert.Equal(IrSeekerPhase.Lost, state.Phase);
        Assert.False(brokenEst.Valid);
        Assert.Equal(0.0, state.TrackIrradianceWm2);
        Assert.Equal(0.0, state.TrackSnr);
        Assert.Equal(0.0, state.LockTimeS);
        Assert.Equal(0.0, state.PostCoastHoldS);
        Assert.Equal(new Vec3d(0.0, 0.0, 0.0), state.LosDirWorld);
        IrSeekerKernel.ValidateState(in state, in g2);

        // 5. Sun moves out of the cone again: the seeker reacquires from Lost on the next eligible tick.
        bool reacquired = IrSeekerKernel.Evaluate(in g2, in state, prims, ReadOnlySpan<DircmBeam>.Empty, envFar, SensorPos, SensorVel, IdentityBody, 0.21, Dt, out state, out _, out IrSeekerDiagnostics reacqDiag);
        Assert.True(reacquired);
        Assert.False(reacqDiag.SunExcluded);
        Assert.Equal(IrSeekerPhase.Locked, state.Phase);
        Assert.True(state.LockTimeS > 0.0);

        // The geometry constants used above are inside / outside the cone as intended.
        Assert.True(AngleDeg(new Vec3d(1.0, 0.0, 0.0), nearAboveHorizon) < 15.0);
        Assert.True(AngleDeg(new Vec3d(1.0, 0.0, 0.0), Normalize(nearSun)) < 15.0);
        Assert.True(AngleDeg(new Vec3d(1.0, 0.0, 0.0), Normalize(farSun)) > 15.0);
        Assert.True(AngleDeg(new Vec3d(1.0, 0.0, 0.0), sideSun) > 60.0);
    }

    private static Vec3d Normalize(Vec3d v)
    {
        double n = Math.Sqrt((v.X * v.X) + (v.Y * v.Y) + (v.Z * v.Z));
        return new Vec3d(v.X / n, v.Y / n, v.Z / n);
    }

    // =====================================================================================
    // Gen 3 two-colour ratio and near-UV / rosette fallback
    // =====================================================================================

    [Fact]
    public void Gen3TwoColorRatioTracksAffordableAircraftAndRejectsMtvFlares()
    {
        IrSeekerSpec g3 = IrSeekerSpec.Default(IrSeekerKind.Gen3TwoColor);

        // Tail-aspect MIL M0.85 night. The calibrated military plume is SWIR-rich (tail SWIR 2777
        // vs MWIR 28.6 W/sr reference), so the two-colour gate REJECTS the plume dwell (rej=1);
        // the admitted hot nozzle + skin (SWIR 31.6+12.6, MWIR_Cont 214.5+10.9 W/sr at the 5 km
        // template) give observed MWIR/SWIR ratios 6.545/6.314/6.091/5.876 and SNRs
        // 62.103/14.070/5.676/2.899 at 3/6/9/12 km. All four stay Locked above the 2.0 threshold.
        (double RangeM, double ExpectedSnr, double ExpectedRatio)[] milTail =
        {
            (3000.0, 62.103, 6.545), (6000.0, 14.070, 6.314), (9000.0, 5.676, 6.091), (12000.0, 2.899, 5.876),
        };
        foreach ((double range, double expectedSnr, double expectedRatio) in milTail)
        {
            ProbeTick t = ProbeStatic(g3, Tail(range), day: false, ticks: 10);
            Assert.True(t.Tone);
            Assert.Equal(IrSeekerPhase.Locked, t.State.Phase);
            Assert.Equal(IrSeekerMode.TwoColorRatio, t.Diag.Mode);
            Assert.Equal(1, t.Diag.SpectralRejectedPrimitives);
            Assert.InRange(t.Diag.Snr, expectedSnr * 0.97, expectedSnr * 1.03);
            Assert.True(t.Diag.Snr >= g3.AcquisitionSnrThreshold, "Admitted MIL nozzle+skin SNR must stay above the 2.0 acquisition threshold.");
            Assert.InRange(t.Diag.Ratio, expectedRatio * 0.98, expectedRatio * 1.02);
            Assert.True(t.Diag.Ratio > 5.0, "MIL nozzle+skin two-colour ratio must stay comfortably above the 1.5 gate.");
            Assert.True(t.Diag.MwirIrradianceWm2 > 0.0 && t.Diag.SwirIrradianceWm2 > 0.0);
            Assert.Equal(0.0, t.Diag.NearUvContrastWm2);
        }

        // Head-on MIL M0.9 night: intake + hot metal, negative SWIR silhouette, one weak positive
        // low-ratio plume dwell rejected; admitted MWIR gives SNR 45.424 at 3 km and a huge ratio.
        ProbeTick head = ProbeStatic(g3, Head(3000.0), day: false, ticks: 10);
        Assert.True(head.Tone);
        Assert.Equal(IrSeekerPhase.Locked, head.State.Phase);
        Assert.True(head.Diag.Ratio > 1.5);
        Assert.Equal(1, head.Diag.SpectralRejectedPrimitives);
        Assert.True(head.Diag.SwirIrradianceWm2 < 0.0, "Head-on SWIR is a cold-sky silhouette (negative contrast) and does not count toward the denominator.");
        Assert.InRange(head.Diag.Snr, 44.0, 47.0);

        // MTV flare with calibrated continuum-only spectrum: source SWIR 400, MWIR_Cont 246,
        // MWIR_Plume 0, LWIR 100 W/sr -> raw MWIR/SWIR 0.615. Observed MWIR/SWIR at 1..22 km:
        // 0.608, 0.600, 0.593, 0.579, 0.559, 0.546, 0.533, 0.520, 0.508, 0.496, 0.484, 0.473;
        // the continuum-only source keeps the observed ratio inside 0.45-0.65 to 22 km (an old
        // CO2-core-heavy fleet fixture fell to 0.265 by 20 km and could be falsely admitted).
        // The "default" composite has raw source ratio (60+300)/120 = 3.0; its observed ratio
        // falls 1.492 -> 0.689 over 1..22 km, below the 1.5 gate at every range. Both are rejected.
        double[] flareRanges = { 1000.0, 2000.0, 3000.0, 5000.0, 8000.0, 10000.0, 12000.0, 14000.0, 16000.0, 18000.0, 20000.0, 22000.0 };
        double[] mtvObserved = { 0.608, 0.600, 0.593, 0.579, 0.559, 0.546, 0.533, 0.520, 0.508, 0.496, 0.484, 0.473 };
        double[] defaultObserved = { 1.492, 1.300, 1.242, 1.159, 1.051, 0.985, 0.925, 0.870, 0.819, 0.772, 0.729, 0.689 };
        RadiantPrimitive mtvSource = FlarePrim("mtv", new Vec3d(1000.0, 0.0, 5000.0), default, 2.0);
        double mtvRawRatio = (mtvSource.IntensitiesWsr[(int)SpectralBand.MwirCont] + mtvSource.IntensitiesWsr[(int)SpectralBand.MwirPlume]) / mtvSource.IntensitiesWsr[(int)SpectralBand.Swir];
        Assert.Equal(0.615, mtvRawRatio, 6);
        Assert.Equal(0.0, mtvSource.IntensitiesWsr[(int)SpectralBand.MwirPlume]);
        RadiantPrimitive defaultSource = FlarePrim("default", new Vec3d(1000.0, 0.0, 5000.0), default, 2.0);
        double defaultRawRatio = (defaultSource.IntensitiesWsr[(int)SpectralBand.MwirCont] + defaultSource.IntensitiesWsr[(int)SpectralBand.MwirPlume]) / defaultSource.IntensitiesWsr[(int)SpectralBand.Swir];
        Assert.Equal(3.0, defaultRawRatio, 6);

        for (int k = 0; k < flareRanges.Length; k++)
        {
            double range = flareRanges[k];
            RadiantPrimitive mtv = FlarePrim("mtv", new Vec3d(range, 0.0, 5000.0), default, 2.0);
            RadiantPrimitive composite = FlarePrim("default", new Vec3d(range, 0.0, 5000.0), default, 2.0);
            foreach ((string name, RadiantPrimitive[] one, double expectedRatio) in new[]
            {
                ("mtv", new[] { mtv }, mtvObserved[k]),
                ("default", new[] { composite }, defaultObserved[k]),
            })
            {
                _ = name;
                ProbeTick t = ProbeStatic(g3, one, day: false, ticks: 10);
                Assert.False(t.Tone);
                Assert.Equal(IrSeekerPhase.Searching, t.State.Phase);
                Assert.Equal(0, t.Diag.Snr);
                Assert.Equal(0.0, t.Diag.TrackedIrradianceWm2);
                Assert.Equal(1, t.Diag.SpectralRejectedPrimitives);
                Assert.True(t.Diag.Ratio > 0.0 && t.Diag.Ratio < 1.5);
                Assert.InRange(t.Diag.Ratio, expectedRatio - 0.006, expectedRatio + 0.006);
                Assert.True(t.Diag.MwirIrradianceWm2 > 0.0 && t.Diag.SwirIrradianceWm2 > 0.0);
                if (name == "mtv")
                {
                    Assert.InRange(t.Diag.Ratio, 0.45, 0.65);
                }

                // Gen 2 sees the very same flare as a strong emitter at 1-5 km: rejection is
                // spectral, not radiometric (measured Gen 2 SNR 15.835 for mtv and 9.509 for
                // default at 5 km, both above the 5.5 acquisition threshold).
                if (range <= 5000.0)
                {
                    ProbeTick g2Sees = ProbeStatic(IrSeekerSpec.Default(IrSeekerKind.Gen2Rosette), one, day: false, ticks: 10);
                    Assert.True(g2Sees.Tone);
                    Assert.True(g2Sees.Diag.Snr > 8.0);
                }
            }
        }

        // Spectrally matched flare (SWIR 65, MWIR_Cont 80, MWIR_Plume 600, LWIR 80): MWIR/SWIR > 1.5
        // -> admitted, like the aircraft; measured ratios 4.899/4.198/3.992/3.702 and SNR
        // 858.122/180.169/74.630/23.936 at 1/2/3/5 km.
        foreach (double range in new[] { 1000.0, 2000.0, 3000.0, 5000.0 })
        {
            RadiantPrimitive spectral = FlarePrim("spectral", new Vec3d(range, 0.0, 5000.0), default, 2.0);
            ProbeTick t = ProbeStatic(g3, new[] { spectral }, day: false, ticks: 10);
            Assert.True(t.Tone);
            Assert.Equal(IrSeekerPhase.Locked, t.State.Phase);
            Assert.True(t.Diag.Ratio > 1.5);
            Assert.Equal(0, t.Diag.SpectralRejectedPrimitives);
            Assert.True(t.Diag.Snr > 20.0);
        }
    }

    [Fact]
    public void Gen3TwoColorRatioTracksAfterburnerTailFromOneToTwentyTwoKm()
    {
        IrSeekerSpec g3 = IrSeekerSpec.Default(IrSeekerKind.Gen3TwoColor);
        // Calibrated afterburner tail (Mach 0.9, night): the 840 K nozzle gives SWIR 736.7 and
        // MWIR_Cont 1558.4 W/sr (continuum ratio 2.12) and the afterburner plume adds SWIR 260,
        // MWIR_Cont 1000, MWIR_Plume 2230 W/sr at the 5 km template. Total tail emission is
        // SWIR ~997 and MWIR ~4801 W/sr; both nozzle and plume are admitted by the 1.5 gate at
        // every tested range (rej=0), and tone/Locked holds from 1 to 22 km. The diag ratio falls
        // from 7.236 at 1 km to 1.625 at 22 km - still far above the observed MTV ratio ceiling
        // of 0.608 (source 0.615), so the separation from the calibrated flare is >1.0 ratio unit
        // even at the longest range.
        (double RangeM, double ExpectedSnr, double ExpectedRatio)[] table =
        {
            (1000.0, 9417.341, 7.236), (5000.0, 302.861, 5.985), (10000.0, 62.250, 1.876),
            (15000.0, 22.881, 1.767), (20000.0, 10.691, 1.664), (22000.0, 8.213, 1.625),
        };
        foreach ((double range, double expectedSnr, double expectedRatio) in table)
        {
            ProbeTick t = ProbeStatic(g3, Tail(range, mach: 0.9, ab: true), day: false, ticks: 10);
            Assert.True(t.Tone, "Afterburner tail must be tracked at " + range.ToString("R", CultureInfo.InvariantCulture) + " m.");
            Assert.Equal(IrSeekerPhase.Locked, t.State.Phase);
            Assert.Equal(IrSeekerMode.TwoColorRatio, t.Diag.Mode);
            Assert.Equal(0, t.Diag.SpectralRejectedPrimitives);
            Assert.True(t.Diag.Ratio > 1.5, "Afterburner ratio must stay above the 1.5 two-colour gate.");
            Assert.True(t.Diag.Ratio > 1.55, "Afterburner ratio must clear the gate with margin; measured minimum is 1.625 at 22 km.");
            Assert.True(t.Diag.Snr >= g3.AcquisitionSnrThreshold, "Gen 3 acquisition threshold is 2.0.");
            Assert.True(t.Diag.MwirIrradianceWm2 > 0.0 && t.Diag.SwirIrradianceWm2 > 0.0);
            Assert.Equal(0.0, t.Diag.NearUvContrastWm2);
            if (range <= 5000.0)
            {
                Assert.InRange(t.Diag.Snr, expectedSnr * 0.97, expectedSnr * 1.03);
                Assert.InRange(t.Diag.Ratio, expectedRatio * 0.98, expectedRatio * 1.02);
                Assert.True(t.Diag.Ratio > 5.0);
            }
            else
            {
                Assert.InRange(t.Diag.Snr, expectedSnr * 0.93, expectedSnr * 1.07);
                Assert.InRange(t.Diag.Ratio, expectedRatio * 0.96, expectedRatio * 1.04);
            }
        }

        // MID-IR (10/15/20/22 km) ratio ordering: monotonically decreasing but always >1.6.
        ProbeTick far1 = ProbeStatic(g3, Tail(20000.0, mach: 0.9, ab: true), day: false, ticks: 10);
        ProbeTick far2 = ProbeStatic(g3, Tail(22000.0, mach: 0.9, ab: true), day: false, ticks: 10);
        Assert.True(far1.Diag.Ratio > far2.Diag.Ratio && far2.Diag.Ratio > 1.6);
        Assert.True(far2.Diag.Snr >= 8.0, "At 22 km the afterburner tail still has >8x the 2.0 acquisition SNR.");
    }

    [Fact]
    public void Gen3RatioIgnoresMtvFlareWhenAircraftIsPresentAndIsPulledBySpectralFlare()
    {
        IrSeekerSpec g3 = IrSeekerSpec.Default(IrSeekerKind.Gen3TwoColor);
        Vec3d acPos = new(3000.0, 0.0, 5000.0);
        double heading = Pi / 6.0; // target at (3000, 0, 5000) flying 30 deg: tail-quarter aspect, R > 1.5
        RadiantPrimitive[] ac = AircraftPrims(acPos, heading, 0.85, ab: false);
        ProbeTick acOnly = ProbeStatic(g3, ac, day: false, ticks: 12);
        Assert.True(acOnly.Tone);
        Assert.Equal(IrSeekerPhase.Locked, acOnly.State.Phase);
        // Tail-quarter MIL M0.85: the SWIR-rich plume is rejected (rej=1); admitted nozzle+skin
        // give ratio 6.545, SNR 57.342 and tracked energy 2.09e-5 W/m^2.
        Assert.True(acOnly.Diag.Ratio > 1.5);
        Assert.Equal(1, acOnly.Diag.SpectralRejectedPrimitives);
        Assert.InRange(acOnly.Diag.Ratio, 6.4, 6.7);
        Assert.InRange(acOnly.Diag.Snr, 56.0, 58.5);
        double acTracked = acOnly.Diag.TrackedIrradianceWm2;
        double acSnr = acOnly.Diag.Snr;
        Vec3d acEst = acOnly.Est.LosDirWorld;

        // Offset burn point 40 m to the side (~0.76 deg at 3 km).
        Vec3d flarePos = new(3000.0, 40.0, 5000.0);

        // MTV flare (observed MWIR/SWIR 0.593 at 3 km < 1.5): rejected in addition to the
        // aircraft's own plume (rej 2 = plume + flare), adds nothing to tracked energy, SNR or
        // the angle estimate. The raw Diag.MwirIrradianceWm2 / SwirIrradianceWm2 / Ratio are
        // reported from the dominant in-gate dwell and may show the rejected MTV (0.593) or a
        // summed dump; the tracked metrics below are the admission proof.
        RadiantPrimitive mtv = FlarePrim("mtv", flarePos, default, 2.0);
        var withMtv = new List<RadiantPrimitive>(ac) { mtv }.ToArray();
        ProbeTick mtvTick = ProbeStatic(g3, withMtv, day: false, ticks: 12);
        Assert.True(mtvTick.Tone);
        Assert.Equal(IrSeekerPhase.Locked, mtvTick.State.Phase);
        Assert.Equal(2, mtvTick.Diag.SpectralRejectedPrimitives);
        Assert.Equal(acTracked, mtvTick.Diag.TrackedIrradianceWm2, 12);
        Assert.Equal(acSnr, mtvTick.Diag.Snr, 9);
        Assert.True(AngleDeg(acEst, mtvTick.Est.LosDirWorld) < 1e-9, "A rejected MTV flare must not bias the angle estimate.");
        Assert.True(mtvTick.Diag.SwirIrradianceWm2 > 4.0 * acOnly.Diag.SwirIrradianceWm2, "The rejected MTV dwell dominates the raw SWIR diagnostic.");

        // Spectrally matched flare at the same offset: admitted (observed ratio 3.992 > 1.5),
        // adds energy and pulls the bright centroid LOS toward itself. Rejection count stays 1
        // (only the aircraft plume); tracked energy rises 2.09e-5 -> 4.80e-5 W/m^2 and SNR
        // 57.342 -> 131.957. This is the exact discriminator: admission is by two-colour ratio.
        RadiantPrimitive spectral = FlarePrim("spectral", flarePos, default, 2.0);
        var withSpectral = new List<RadiantPrimitive>(ac) { spectral }.ToArray();
        ProbeTick spectralTick = ProbeStatic(g3, withSpectral, day: false, ticks: 12);
        Assert.True(spectralTick.Tone);
        Assert.Equal(IrSeekerPhase.Locked, spectralTick.State.Phase);
        Assert.Equal(1, spectralTick.Diag.SpectralRejectedPrimitives);
        Assert.True(spectralTick.Diag.TrackedIrradianceWm2 > acTracked * 1.5);
        Assert.True(spectralTick.Diag.Snr > acSnr * 1.5);
        Assert.InRange(spectralTick.Diag.TrackedIrradianceWm2, 4.5e-5, 5.1e-5);
        Assert.InRange(spectralTick.Diag.Snr, 129.0, 135.0);
        double pullDeg = AngleDeg(acEst, spectralTick.Est.LosDirWorld);
        Assert.True(pullDeg > 0.1, "An admitted spectral flare at 0.76 deg offset must shift the tracked centroid toward the flare.");
    }

    [Fact]
    public void Gen3NearUvDayModeRejectsUvBrightMtvFlaresWhileNightFallsBackToMwIRRosette()
    {
        IrSeekerSpec g3Uv = IrSeekerSpec.Default(IrSeekerKind.Gen3TwoColor, IrSeekerMode.TwoColorNearUv);
        PropagateProbeTick(out _, out _);
        RawProbe(g3Uv, Head(8000.0), DayEnv, 10, out IrSeekerState headState, out bool headTone, out OrdnanceTrackEstimate headEst, out IrSeekerDiagnostics headDiag);
        Assert.True(headTone);
        Assert.Equal(IrSeekerPhase.Locked, headState.Phase);
        Assert.Equal(IrSeekerMode.TwoColorNearUv, headDiag.Mode);
        Assert.True(headDiag.NearUvContrastWm2 < 0.0, "A hot aircraft silhouette is negative near-UV contrast.");
        Assert.True(headDiag.SwirIrradianceWm2 < 0.0);
        Assert.Equal(0, headDiag.SpectralRejectedPrimitives);
        Assert.True(headDiag.Snr > 2.0);
        Assert.True(headEst.Valid);

        RawProbe(g3Uv, Head(10000.0), DayEnv, 10, out _, out bool headFarTone, out _, out IrSeekerDiagnostics headFarDiag);
        Assert.False(headFarTone);
        Assert.Equal(IrSeekerMode.TwoColorNearUv, headFarDiag.Mode);
        Assert.True(headFarDiag.NearUvContrastWm2 < 0.0);
        Assert.True(headFarDiag.Snr < 2.0);

        // UV-bright MTV flare in daylight: positive near-UV contrast is opaque to the silhouette gate -> rejected.
        foreach (double range in new[] { 2000.0, 4000.0, 6000.0 })
        {
            RadiantPrimitive uvFlare = FlarePrim("uvmtv", new Vec3d(range, 0.0, 5000.0), default, 2.0);
            RawProbe(g3Uv, new[] { uvFlare }, DayEnv, 10, out IrSeekerState dayState, out bool dayTone, out _, out IrSeekerDiagnostics dayDiag);
            Assert.False(dayTone);
            Assert.Equal(IrSeekerPhase.Searching, dayState.Phase);
            Assert.Equal(IrSeekerMode.TwoColorNearUv, dayDiag.Mode);
            Assert.True(dayDiag.NearUvContrastWm2 > 0.0);
            Assert.Equal(1, dayDiag.SpectralRejectedPrimitives);
            Assert.Equal(0.0, dayDiag.TrackedIrradianceWm2);
            Assert.Equal(0.0, dayDiag.Snr);

            // Daytime pure-MTV flare (no near-UV excess) also fails the silhouette gate (near-zero/positive UV).
            RadiantPrimitive mtv = FlarePrim("mtv", new Vec3d(range, 0.0, 5000.0), default, 2.0);
            RawProbe(g3Uv, new[] { mtv }, DayEnv, 10, out _, out bool mtvTone, out _, out IrSeekerDiagnostics mtvDiag);
            Assert.False(mtvTone);
            Assert.Equal(IrSeekerMode.TwoColorNearUv, mtvDiag.Mode);
            Assert.Equal(1, mtvDiag.SpectralRejectedPrimitives);
            Assert.Equal(0.0, mtvDiag.TrackedIrradianceWm2);

            // Night with the same UV-bright flare: no near-UV background -> Rosette fallback on MWIR; the flare is tracked.
            RawProbe(g3Uv, new[] { uvFlare }, NightEnv, 10, out IrSeekerState nightState, out bool nightTone, out _, out IrSeekerDiagnostics nightDiag);
            Assert.True(nightTone);
            Assert.Equal(IrSeekerPhase.Locked, nightState.Phase);
            Assert.Equal(IrSeekerMode.RosetteFallback, nightDiag.Mode);
            Assert.Equal(0, nightDiag.SpectralRejectedPrimitives);
            Assert.True(nightDiag.Snr > 8.0);
            Assert.True(nightDiag.TrackedIrradianceWm2 > 0.0);
        }

        // Mode selection is purely radiometric day/night: the same aircraft tail is tracked in Near-UV day
        // silhouette mode and in Rosette fallback at night.
        ProbeTick dayTail = ProbeTicks(g3Uv, Tail(6000.0), 10, DayEnv)[9];
        Assert.True(dayTail.Tone);
        Assert.Equal(IrSeekerMode.TwoColorNearUv, dayTail.Diag.Mode);
        Assert.True(dayTail.Diag.NearUvContrastWm2 < 0.0);
        ProbeTick nightTail = ProbeTicks(g3Uv, Tail(6000.0), 10, NightEnv)[9];
        Assert.True(nightTail.Tone);
        Assert.Equal(IrSeekerMode.RosetteFallback, nightTail.Diag.Mode);
        Assert.True(nightTail.Diag.Snr > dayTail.Diag.Snr);
        Assert.True(nightTail.Diag.MwirIrradianceWm2 > 0.0);
    }

    [Fact]
    public void Gen3NearUvDayKeepsAircraftWhenUvBrightFlareIsPresent()
    {
        IrSeekerSpec g3Uv = IrSeekerSpec.Default(IrSeekerKind.Gen3TwoColor, IrSeekerMode.TwoColorNearUv);
        Vec3d acPos = new(3000.0, 0.0, 5000.0);
        RadiantPrimitive[] ac = AircraftPrims(acPos, 0.0, 0.85, ab: false);
        RawProbe(g3Uv, ac, DayEnv, 12, out IrSeekerState acState, out bool acTone, out OrdnanceTrackEstimate acEst, out IrSeekerDiagnostics acDiag);
        Assert.True(acTone);
        Assert.Equal(IrSeekerMode.TwoColorNearUv, acDiag.Mode);
        Assert.Equal(0, acDiag.SpectralRejectedPrimitives);
        double acTracked = acDiag.TrackedIrradianceWm2;
        double acSnr = acDiag.Snr;
        Assert.True(acTracked > 0.0);

        RadiantPrimitive uvFlare = FlarePrim("uvmtv", new Vec3d(3000.0, 40.0, 5000.0), default, 2.0);
        var mixed = new List<RadiantPrimitive>(ac) { uvFlare }.ToArray();
        RawProbe(g3Uv, mixed, DayEnv, 12, out IrSeekerState mixState, out bool mixTone, out OrdnanceTrackEstimate mixEst, out IrSeekerDiagnostics mixDiag);
        Assert.True(mixTone);
        Assert.Equal(IrSeekerPhase.Locked, mixState.Phase);
        Assert.Equal(IrSeekerMode.TwoColorNearUv, mixDiag.Mode);
        Assert.True(mixDiag.SpectralRejectedPrimitives >= 1);
        Assert.Equal(acTracked, mixDiag.TrackedIrradianceWm2, 12);
        Assert.Equal(acSnr, mixDiag.Snr, 9);
        Assert.True(AngleDeg(acEst.LosDirWorld, mixEst.LosDirWorld) < 1e-9, "A UV-bright flare rejected by the silhouette gate must not bias the day Near-UV estimate.");
        Assert.True(mixDiag.TrackedIrradianceWm2 < 1.0e-5);
    }

    // ------------------------------------------------------------------ raw probe for day/night tests

    private static void PropagateProbeTick(out int unusedA, out int unusedB)
    {
        unusedA = 0;
        unusedB = 0;
    }

    private static void RawProbe(IrSeekerSpec spec, RadiantPrimitive[] prims, OpticalEnvironment env, int ticks, out IrSeekerState state, out bool lastTone, out OrdnanceTrackEstimate lastEst, out IrSeekerDiagnostics lastDiag)
    {
        state = IrSeekerKernel.InitializeState(in spec);
        lastTone = false;
        lastEst = default;
        lastDiag = default;
        for (int i = 0; i < ticks; i++)
        {
            lastTone = IrSeekerKernel.Evaluate(in spec, in state, prims, ReadOnlySpan<DircmBeam>.Empty, env, SensorPos, SensorVel, IdentityBody, i * Dt, Dt, out state, out lastEst, out lastDiag);
        }
    }

    // =====================================================================================
    // Dynamic flare / IRCCM scenarios
    // =====================================================================================

    private sealed class FlareScenario
    {
        public IrSeekerSpec Spec = null!;
        public double R0 = 2500.0;
        public double HeadingDeg = 160.0;
        public double Mach = 0.85;
        public bool Ab;
        public double ReleaseS = 0.6;
        public Vec3d EjectWorld;
        public string FlareName = "mtv";
        public bool FlareEnabled = true;
        public double EndS = 2.6;
        public double DtS = 0.01;
        public bool TruthSwir;
    }

    private sealed class FlareOutcome
    {
        public bool ToneFinal;
        public bool EverLocked;
        public bool Survived;
        public bool Captured;
        public bool LostFinal;
        public double ErrAircraftDeg;
        public double ErrFlareDeg;
        public double MaxErrAircraftDeg;
        public double FirstLockT = -1.0;
        public int CoastTriggers;
        public int BrightTriggers;
        public int CentTriggers;
        public int CoastingTicks;
        public int LockedTicks;
        public string FinalPhase = string.Empty;
        public string TriggerKind = string.Empty;
    }

    /// <summary>
    /// Closed-loop kinematic scenario: a target flies at constant heading/Mach from (R0, 0, 5000) m while
    /// the sensor stays at (0, 0, 5000) m caged along +X. At ReleaseS a physical flare is ejected with
    /// velocity = target velocity + EjectWorld and integrated with quadratic drag (mass/area bloom from the
    /// baked ballistic definition), 80 N thrust along velocity for the first 0.8 s and gravity. At the end
    /// of the run the tracked LOS is compared with the true brightness centroid of the aircraft primitives
    /// and with the flare direction.
    /// </summary>
    private static FlareOutcome RunFlareScenario(FlareScenario sc)
    {
        double psi = sc.HeadingDeg * Pi / 180.0;
        double speed = sc.Mach * 320.0;
        Vec3d targetVel = new(Math.Cos(psi) * speed, Math.Sin(psi) * speed, 0.0);
        Vec3d targetPos = new(sc.R0, 0.0, 5000.0);
        Vec3d flarePos = default;
        Vec3d flareVel = default;
        double flareAge = 0.0;
        bool flareOut = false;
        bool released = false;
        IrSeekerState state = IrSeekerKernel.InitializeState(in sc.Spec);
        Span<RadiantPrimitive> prims = stackalloc RadiantPrimitive[64];
        var res = new FlareOutcome();
        int steps = (int)Math.Round(sc.EndS / sc.DtS);
        double t = 0.0;
        int lastNAircraft = 0;
        for (int step = 0; step < steps; step++)
        {
            if (sc.FlareEnabled && !released && t + 1e-9 >= sc.ReleaseS)
            {
                released = true;
                flarePos = targetPos;
                flareVel = new Vec3d(targetVel.X + sc.EjectWorld.X, targetVel.Y + sc.EjectWorld.Y, targetVel.Z + sc.EjectWorld.Z);
                flareAge = 0.0;
                flareOut = true;
            }

            int n = 0;
            ThermalSourceProfile tp = AircraftAt(targetPos, psi, sc.Mach, sc.Ab);
            n += ThermalSignatureModel.EvaluatePrimitives(new ReadOnlySpan<ThermalSourceProfile>(in tp), SensorPos, prims.Slice(n));
            int nA = n;
            bool haveFlare = false;
            if (flareOut)
            {
                var fs = new BallisticState(flarePos, flareVel, flareAge, true, 1.0);
                RadiantPrimitive fp = FlareDefs.Value[sc.FlareName].EvaluateRadiantPrimitive(in fs);
                if (FlareIsLive(in fp))
                {
                    prims[n++] = fp;
                    haveFlare = true;
                }

                if (flareAge >= 4.45)
                {
                    flareOut = false;
                }
            }

            bool tone = IrSeekerKernel.Evaluate(in sc.Spec, in state, prims[..n], ReadOnlySpan<DircmBeam>.Empty, NightEnv, SensorPos, SensorVel, IdentityBody, t, sc.DtS, out IrSeekerState next, out OrdnanceTrackEstimate est, out IrSeekerDiagnostics diag);
            if (tone)
            {
                Vec3d truth = TruthDir(prims, nA, sc.TruthSwir);
                double errA = AngleDeg(est.LosDirWorld, truth);
                if (errA > res.MaxErrAircraftDeg)
                {
                    res.MaxErrAircraftDeg = errA;
                }

                if (!res.EverLocked)
                {
                    res.EverLocked = true;
                    res.FirstLockT = t;
                }
            }

            if (next.Phase == IrSeekerPhase.Locked)
            {
                res.LockedTicks++;
            }

            if (next.Phase == IrSeekerPhase.Coasting)
            {
                res.CoastingTicks++;
            }

            if (diag.IrccmBrightnessJump)
            {
                res.BrightTriggers++;
                res.TriggerKind += "B";
            }

            if (diag.IrccmCentroidJump)
            {
                res.CentTriggers++;
                res.TriggerKind += "C";
            }

            if (next.Phase == IrSeekerPhase.Coasting && state.Phase != IrSeekerPhase.Coasting)
            {
                res.CoastTriggers++;
            }

            state = next;
            res.FinalPhase = next.Phase.ToString();
            lastNAircraft = nA;
            _ = haveFlare;

            // Advance kinematics: target constant velocity; flare quadratic drag + burn thrust + gravity.
            targetPos = new Vec3d(targetPos.X + (targetVel.X * sc.DtS), targetPos.Y + (targetVel.Y * sc.DtS), targetPos.Z);
            if (flareOut)
            {
                Vec3d v = flareVel;
                double sp = Math.Sqrt((v.X * v.X) + (v.Y * v.Y) + (v.Z * v.Z));
                double m = 0.25 * Math.Max(0.35, 1.0 - (0.65 * Math.Min(flareAge, 4.5) / 4.5));
                double area = 0.0019634954 * (1.0 + (3.0 * Math.Min(flareAge / 0.2, 1.0)));
                double cd = 0.6 + (0.1 * Math.Min(flareAge / 1.0, 1.0));
                double dragK = 0.5 * 0.736 * area * cd / m;
                double ax = -dragK * sp * v.X;
                double ay = -dragK * sp * v.Y;
                double az = -dragK * sp * v.Z;
                if (flareAge < 0.8 && sp > 1.0)
                {
                    double thrust = 80.0 / m;
                    ax += thrust * v.X / sp;
                    ay += thrust * v.Y / sp;
                    az += thrust * v.Z / sp;
                }

                az -= 9.80665;
                flareVel = new Vec3d(flareVel.X + (ax * sc.DtS), flareVel.Y + (ay * sc.DtS), flareVel.Z + (az * sc.DtS));
                flarePos = new Vec3d(flarePos.X + (flareVel.X * sc.DtS), flarePos.Y + (flareVel.Y * sc.DtS), flarePos.Z + (flareVel.Z * sc.DtS));
                flareAge += sc.DtS;
            }

            t += sc.DtS;
        }

        res.ToneFinal = state.Phase is IrSeekerPhase.Locked or IrSeekerPhase.Coasting;
        res.LostFinal = !res.ToneFinal;
        Vec3d acDir = TruthDir(prims, 0, sc.TruthSwir);
        // Recompute the final aircraft truth direction from the last tick's aircraft primitives (indices 0..nA-1
        // are overwritten each tick; nA is the count from the last tick).
        acDir = TruthDir(prims, lastNAircraft, sc.TruthSwir);
        Vec3d flDir = Dir(SensorPos, flarePos);
        res.ErrAircraftDeg = res.ToneFinal ? AngleDeg(state.LosDirWorld, acDir) : double.NaN;
        res.ErrFlareDeg = res.ToneFinal && released ? AngleDeg(state.LosDirWorld, flDir) : double.NaN;
        if (res.ToneFinal)
        {
            bool closerToFlare = released && res.ErrFlareDeg < res.ErrAircraftDeg;
            res.Survived = !closerToFlare && res.ErrAircraftDeg < 0.35;
            res.Captured = !res.Survived;
        }

        return res;
    }

    private static double TotalMwirWsr(RadiantPrimitive[] prims)
    {
        double total = 0.0;
        foreach (RadiantPrimitive p in prims)
        {
            total += p.IntensitiesWsr[(int)SpectralBand.MwirCont] + p.IntensitiesWsr[(int)SpectralBand.MwirPlume];
        }

        return total;
    }

    private static Vec3d TruthDir(ReadOnlySpan<RadiantPrimitive> prims, int count, bool swir)
    {
        double sx = 0.0, sy = 0.0, sz = 0.0;
        for (int k = 0; k < count; k++)
        {
            Vec3d dk = Dir(SensorPos, prims[k].PositionM);
            double wk = swir
                ? prims[k].IntensitiesWsr[(int)SpectralBand.Swir]
                : prims[k].IntensitiesWsr[(int)SpectralBand.MwirCont] + prims[k].IntensitiesWsr[(int)SpectralBand.MwirPlume];
            if (!(wk > 0.0))
            {
                continue;
            }

            double nk = Math.Sqrt((dk.X * dk.X) + (dk.Y * dk.Y) + (dk.Z * dk.Z));
            sx += wk * dk.X / nk;
            sy += wk * dk.Y / nk;
            sz += wk * dk.Z / nk;
        }

        double n = Math.Sqrt((sx * sx) + (sy * sy) + (sz * sz));
        if (!(n > 0.0))
        {
            return default;
        }

        return new Vec3d(sx / n, sy / n, sz / n);
    }

    [Fact]
    public void Gen2IrccmBrightnessJumpCoastSurvivesFlareWhileCounterfactualWithoutIrccmIsCaptured()
    {
        IrSeekerSpec on = IrSeekerSpec.Default(IrSeekerKind.Gen2Rosette);
        // IRCCM disabled counterfactual: an unreachable brightness eta (10^8) and the maximum allowed centroid
        // step (0.5 rad = 28.6 deg), so neither trigger can ever fire. Everything else is identical.
        IrSeekerSpec off = on with { IrccmBrightnessJumpEta = 1.0e8, IrccmCentroidStepRad = 0.5 };
        off.Validate();

        (int onCaptured, int onSurvived, int onLost, int onCoasted, int onBright, int onCent, int onLockedFinal) = SweepIrccm(on, 12345);
        (int offCaptured, int offSurvived, int offLost, int offCoasted, int _, int _, int _) = SweepIrccm(off, 12345);
        // Afterburner counterfactual: the same 100-run sweep with Ab=true, but at near-head-on headings
        // 178-180 deg. At the MIL sweep's 150-179 deg geometry the afterburning target is viewed at
        // 30 deg or more off the nose and its nozzle + plume present 1600-9300 W/sr of MWIR, so the
        // calibrated 246 W/sr MTV flare is radiometrically negligible and even IRCCM-off is only
        // captured 12/100 (IRCCM-on 10/100): there is no seduction to prevent and the counterfactual
        // is not meaningful. Near head-on the afterburner is largely hidden behind the fuselage: the
        // target presents ~406-672 W/sr MWIR against the same 246 W/sr flare, so IRCCM-off is seduced
        // (98/100 captured) and the abruptness-guarded brightness trigger + narrow-gate coast saves
        // the seeker with IRCCM-on (4/100 captured). The sweep is genuinely afterburning: at 2.5 km,
        // heading 178 deg, Mach 0.85 the Ab=true envelope emits >2.4x the MWIR of Ab=false (406 vs 165 W/sr).
        double heading178 = 178.0 * Pi / 180.0;
        double abMwirAt178 = TotalMwirWsr(AircraftPrims(new Vec3d(2500.0, 0.0, 5000.0), heading178, 0.85, ab: true));
        double milMwirAt178 = TotalMwirWsr(AircraftPrims(new Vec3d(2500.0, 0.0, 5000.0), heading178, 0.85, ab: false));
        Assert.True(abMwirAt178 > 2.0 * milMwirAt178, "The AB sweep target must carry a real afterburner MWIR signature.");
        Assert.InRange(abMwirAt178, 380.0, 430.0);
        Assert.InRange(milMwirAt178, 150.0, 180.0);
        (int abCaptured, int abSurvived, int abLost, int abCoasted, int abBright, int abCent, int abLockedFinal) =
            SweepIrccm(on, 12345, ab: true, headingMinDeg: 178.0, headingSpanDeg: 2.0);
        (int abOffCaptured, int abOffSurvived, int abOffLost, int abOffCoasted, int abOffBright, int abOffCent, int abOffLockedFinal) =
            SweepIrccm(off, 12345, ab: true, headingMinDeg: 178.0, headingSpanDeg: 2.0);

        // Acceptance: a 100-run deterministic sweep of a crossing/head-on MIL target releasing one MTV flare.
        Assert.True(onCaptured <= 15, "IRCCM-on capture rate must stay <= 15%; got " + onCaptured.ToString(CultureInfo.InvariantCulture) + "/100.");
        Assert.True(onSurvived >= 85, "IRCCM-on should keep tracking the aircraft in >= 85% of runs; got " + onSurvived.ToString(CultureInfo.InvariantCulture) + "/100.");
        Assert.True(onLost <= 2, "IRCCM-on should rarely lose lock entirely; got " + onLost.ToString(CultureInfo.InvariantCulture) + "/100.");
        Assert.True(onCoasted >= 95, "Nearly every IRCCM-on run must have entered the narrow-gate coast; got " + onCoasted.ToString(CultureInfo.InvariantCulture) + "/100.");
        Assert.True(onBright >= 95, "Nearly every IRCCM-on run must show the brightness-jump trigger; got " + onBright.ToString(CultureInfo.InvariantCulture) + "/100.");
        // onLockedFinal counts ToneFinal && FinalPhase == "Locked" only: a minority of runs are still
        // inside a legitimate later coast (or settling hold) when the sweep window ends, and those are
        // excluded from this stricter count; ToneFinal/Survived remain the tracking-quality gates.
        Assert.True(onLockedFinal >= 80, "IRCCM-on runs should end with a valid tone in the Locked phase on the aircraft after the flare (coasting final ticks do not count); got " + onLockedFinal.ToString(CultureInfo.InvariantCulture) + "/100.");

        Assert.True(offCoasted == 0, "IRCCM-off counterfactual must never coast.");
        Assert.True(offCaptured >= 45, "IRCCM-off flare capture must be clearly higher (>= 45%); got " + offCaptured.ToString(CultureInfo.InvariantCulture) + "/100.");
        Assert.True(offCaptured >= onCaptured + 30, "IRCCM must reduce flare capture by at least 30 percentage points.");
        Assert.True(offSurvived + offCaptured + offLost == 100);
        Assert.True(abCaptured <= 15,
            "Afterburning no-turn 100-run single-MTV capture must be <= 15%; got " + abCaptured.ToString(CultureInfo.InvariantCulture) + "/100 (survived " + abSurvived.ToString(CultureInfo.InvariantCulture) + ", lost " + abLost.ToString(CultureInfo.InvariantCulture) + ", coasted " + abCoasted.ToString(CultureInfo.InvariantCulture) + ", bright " + abBright.ToString(CultureInfo.InvariantCulture) + ", cent " + abCent.ToString(CultureInfo.InvariantCulture) + ", lockedFinal " + abLockedFinal.ToString(CultureInfo.InvariantCulture) + ").");
        Assert.True(abSurvived + abCaptured + abLost == 100);
        Assert.True(abSurvived >= 85, "IRCCM-on AB runs should keep the aircraft in >= 85%; got " + abSurvived.ToString(CultureInfo.InvariantCulture) + "/100.");
        Assert.True(abLost <= 2, "IRCCM-on AB runs should rarely lose lock; got " + abLost.ToString(CultureInfo.InvariantCulture) + "/100.");
        Assert.True(abCoasted >= 95, "Nearly every IRCCM-on AB run must enter the narrow-gate coast; got " + abCoasted.ToString(CultureInfo.InvariantCulture) + "/100.");
        Assert.True(abBright >= 95, "The physical flare ignition must trip the brightness-jump trigger in nearly every AB run; got " + abBright.ToString(CultureInfo.InvariantCulture) + "/100.");
        // LockedFinal excludes runs still inside a legitimate coast/settling hold at EndS; measured 65/100
        // for AB (96 survive with a valid tone). The gate is that a majority has already settled Locked.
        Assert.True(abLockedFinal >= 60, "IRCCM-on AB runs should mostly end Locked on the aircraft after the flare; got " + abLockedFinal.ToString(CultureInfo.InvariantCulture) + "/100.");
        Assert.Equal(0, abOffCoasted);
        Assert.Equal(0, abOffBright);
        Assert.Equal(0, abOffCent);
        Assert.Equal(100, abOffLockedFinal);
        Assert.True(abOffSurvived + abOffCaptured + abOffLost == 100);
        Assert.True(abOffCaptured >= 75, "IRCCM-off near-head-on AB capture must be high (>= 75%); got " + abOffCaptured.ToString(CultureInfo.InvariantCulture) + "/100.");
        Assert.True(abOffCaptured >= abCaptured + 50, "IRCCM must reduce near-head-on AB flare capture by at least 50 percentage points; on=" + abCaptured.ToString(CultureInfo.InvariantCulture) + " off=" + abOffCaptured.ToString(CultureInfo.InvariantCulture) + ".");

        // Representative single run: inspect the phase sequence and the trigger flags on the engagement.
        FlareScenario rep = new()
        {
            Spec = on,
            R0 = 2500.0,
            HeadingDeg = 165.0,
            Mach = 0.85,
            ReleaseS = 0.6,
            EjectWorld = new Vec3d(-30.0, -70.0, -10.0),
            FlareName = "mtv",
            EndS = 2.6,
        };
        FlareOutcome onRun = RunFlareScenario(rep);
        Assert.True(onRun.EverLocked);
        Assert.True(onRun.BrightTriggers >= 1, "The physical flare ignition must trip the brightness-jump trigger.");
        Assert.True(onRun.CoastTriggers >= 1);
        Assert.True(onRun.CoastingTicks >= 40, "A coast lasts ~0.8 s (80 ticks at 10 ms), so many coasting ticks must be observed.");
        Assert.True(onRun.ToneFinal);
        Assert.Equal("Locked", onRun.FinalPhase);
        Assert.True(onRun.Survived);
        Assert.False(onRun.Captured);
        Assert.True(onRun.ErrAircraftDeg < 0.35);
        Assert.True(onRun.ErrFlareDeg > 2.0);
        Assert.True(onRun.MaxErrAircraftDeg < 0.8, "During coast and narrow-gate reacquisition the estimate must stay near the aircraft, not drift toward the flare.");

        rep.Spec = off;
        FlareOutcome offRun = RunFlareScenario(rep);
        Assert.True(offRun.EverLocked);
        Assert.Equal(0, offRun.CoastTriggers);
        Assert.Equal(0, offRun.BrightTriggers);
        Assert.Equal(0, offRun.CentTriggers);
        Assert.True(offRun.ToneFinal);
        Assert.True(offRun.Captured, "Without IRCCM the same flare must capture the seeker.");
        Assert.False(offRun.Survived);
        Assert.True(offRun.ErrFlareDeg < 0.35, "The captured seeker tracks the flare itself.");
        Assert.True(offRun.ErrAircraftDeg > 2.0);
    }

    private static (int Captured, int Survived, int Lost, int Coasted, int Bright, int Cent, int LockedFinal) SweepIrccm(
        IrSeekerSpec spec, int seed, bool ab = false, double headingMinDeg = 150.0, double headingSpanDeg = 29.0)
    {
        var rng = new Random(seed);
        int captured = 0, survived = 0, lost = 0, coasted = 0, bright = 0, cent = 0, lockedFinal = 0;
        for (int run = 0; run < 100; run++)
        {
            double heading = headingMinDeg + (rng.NextDouble() * headingSpanDeg);
            double release = 0.4 + (rng.NextDouble() * 0.45);
            double r0 = 2200.0 + (rng.NextDouble() * 800.0);
            _ = -60.0 + (rng.NextDouble() * 120.0); // y0 spread sampled in the calibration sweep; target starts on the X axis here
            double ejectX = -30.0 + (rng.NextDouble() * 40.0);
            double ejectY = -(45.0 + (rng.NextDouble() * 45.0));
            double ejectZ = -15.0 + (rng.NextDouble() * 15.0);
            var sc = new FlareScenario
            {
                Spec = spec,
                R0 = r0,
                HeadingDeg = heading,
                Mach = 0.85,
                Ab = ab,
                ReleaseS = release,
                EjectWorld = new Vec3d(ejectX, ejectY, ejectZ),
                FlareName = "mtv",
                EndS = 2.6,
            };
            FlareOutcome r = RunFlareScenario(sc);
            if (r.Captured)
            {
                captured++;
            }
            else if (r.Survived)
            {
                survived++;
            }
            else
            {
                lost++;
            }

            if (r.CoastTriggers > 0)
            {
                coasted++;
            }

            if (r.BrightTriggers > 0)
            {
                bright++;
            }

            if (r.CentTriggers > 0)
            {
                cent++;
            }

            if (r.ToneFinal && r.FinalPhase == "Locked")
            {
                lockedFinal++;
            }
        }

        return (captured, survived, lost, coasted, bright, cent, lockedFinal);
    }

    // ------------------------------------------------------------------ kinematic gimbal / slew break-lock

    private sealed class KinematicTick
    {
        public bool Tone;
        public IrSeekerState State;
        public OrdnanceTrackEstimate Est;
        public IrSeekerDiagnostics Diag;
        public double TargetThetaRad;
    }

    /// <summary>
    /// Drives the real kernel (no DIRCM beams at all) against an emitter whose attitude is held
    /// tail-on (heading 0, Mach 0.85: admitted MIL nozzle+skin, MWIR ~236 W/sr, SWIR ~894 W/sr so
    /// the Gen 3 two-colour ratio is ~6.5) while its position translates across the sensor line
    /// of sight at a constant lateral speed: position = (rangeM, lateralSpeedMps * t, 5000), sensor
    /// fixed at (0, 0, 5000) with identity body. This isolates gimbal/slew kinematics from aspect
    /// changes and from IRCCM triggers: the range never closes, so in-gate energy is constant or
    /// slowly falling and the brightness/centroid triggers stay silent (verified in the tests).
    /// </summary>
    private static KinematicTick[] RunTranslatingTarget(IrSeekerSpec spec, double rangeM, double lateralSpeedMps, int ticks)
    {
        var result = new KinematicTick[ticks];
        IrSeekerState state = IrSeekerKernel.InitializeState(in spec);
        for (int i = 0; i < ticks; i++)
        {
            double t = i * Dt;
            Vec3d pos = new(rangeM, lateralSpeedMps * t, 5000.0);
            RadiantPrimitive[] prims = AircraftPrims(pos, 0.0, 0.85, ab: false);
            bool tone = IrSeekerKernel.Evaluate(in spec, in state, prims, ReadOnlySpan<DircmBeam>.Empty, NightEnv, SensorPos, SensorVel, IdentityBody, t, Dt, out IrSeekerState next, out OrdnanceTrackEstimate est, out IrSeekerDiagnostics diag);
            state = next;
            result[i] = new KinematicTick
            {
                Tone = tone,
                State = next,
                Est = est,
                Diag = diag,
                TargetThetaRad = Math.Atan2(lateralSpeedMps * t, rangeM),
            };
        }

        return result;
    }

    private static double BoresightAngleRad(in IrSeekerState state)
        => Math.Acos(Math.Clamp(state.GimbalDirBody.X, -1.0, 1.0));

    [Fact]
    public void GimbalStopBreaksLockOnGen2AndGen3WithoutDircmBeams()
    {
        // Real production Gen 2 / Gen 3 kernels, no DIRCM beams. The tail-on emitter translates
        // laterally at 300 m/s from 3 km: the LOS sweeps 0 -> 90 deg while the range stays
        // 3.0-7.2 km and the Gen 3 admissibility (MWIR/SWIR ratio ~6.5, rej=1 plume) stays healthy.
        // Measured:
        //   Gen 2 (gimbal limit 0.9000 rad = 51.57 deg, scan FOV 0.035 rad = 2.006 deg):
        //     tracks Locked to tick 1351, GimbalAtLimit true on ticks 1259..1351 (93 ticks).
        //     Last Locked tick: target LOS 53.49 deg, gimbal pinned at 51.57 deg (1.92 deg lag
        //     inside the scan FOV, SNR 9.72). Lost from tick 1352 at target LOS 53.51 deg
        //     (offset 1.94 deg = FOV edge); at the edge only a residual sliver of the target is
        //     inside the gate, its SNR is 1.85 < the 2.75 Gen 2 track threshold, so the track is
        //     reset before slew (per-tick flag cleared on the Lost tick).
        //   Gen 3 (gimbal limit 1.0472 rad = 60.00 deg, scan FOV 0.035 rad):
        //     tracks Locked to tick 1881, GimbalAtLimit true on ticks 1730..1881 (152 ticks).
        //     Last Locked tick: target LOS 62.00 deg, gimbal pinned at 60.00 deg (2.00 deg lag at
        //     the FOV edge, SNR 1.71). Lost from tick 1882 at target LOS 62.02 deg; the centroid
        //     is now 2.02 deg outside the gate so zero energy is admitted (SNR 0).
        // In both cases the gimbal is physically pinned at its mechanical stop (|GimbalDirBody|
        // angle = the limit, unchanged for dozens of ticks) and the target LOS is beyond the stop,
        // so the centroid sits at the scan-FOV edge until the track fails. The flag is reported on
        // the Locked ticks; on the first Lost tick the track already fails validity before slew,
        // so the per-tick flag is cleared there (kernel behaviour, recorded).
        // Controls with GimbalLimitRad=1.4 stay Locked through all 2300 ticks with the gimbal
        // traversing past the default stop, proving the default loss is caused by the stop.
        IrSeekerSpec g2 = IrSeekerSpec.Default(IrSeekerKind.Gen2Rosette);
        IrSeekerSpec g3 = IrSeekerSpec.Default(IrSeekerKind.Gen3TwoColor);
        foreach ((string label, IrSeekerSpec spec, int ticksToRun, int expectedFirstGimbal, int expectedLost, int expectedGimbalTicks) in new[]
        {
            ("Gen2", g2, 1400, 1259, 1352, 93),
            ("Gen3", g3, 1960, 1730, 1882, 152),
        })
        {
            KinematicTick[] ticks = RunTranslatingTarget(spec, 3000.0, 300.0, ticksToRun);
            int firstGimbal = Array.FindIndex(ticks, t => t.Diag.GimbalAtLimit);
            int firstLost = Array.FindIndex(ticks, t => t.State.Phase == IrSeekerPhase.Lost);
            int gimbalTicks = 0;
            int gimbalLockedTicks = 0;
            int coastTicks = 0;
            foreach (KinematicTick t in ticks)
            {
                Assert.False(t.Diag.IrccmBrightnessJump, label + ": the translating fixture must not trip the brightness trigger.");
                Assert.False(t.Diag.IrccmCentroidJump, label + ": the translating fixture must not trip the centroid trigger.");
                if (t.Diag.GimbalAtLimit)
                {
                    gimbalTicks++;
                    if (t.State.Phase == IrSeekerPhase.Locked)
                    {
                        gimbalLockedTicks++;
                    }
                }

                if (t.State.Phase == IrSeekerPhase.Coasting)
                {
                    coastTicks++;
                }
            }

            Assert.Equal(0, coastTicks);
            Assert.Equal(expectedFirstGimbal, firstGimbal);
            Assert.Equal(expectedLost, firstLost);
            Assert.Equal(expectedGimbalTicks, gimbalTicks);
            Assert.Equal(expectedGimbalTicks, gimbalLockedTicks);
            Assert.True(firstGimbal > 0 && firstGimbal < firstLost, label + ": the gimbal stop must be reached while Locked before lock is lost.");
            Assert.True(ticks[firstGimbal].Tone);
            Assert.Equal(IrSeekerPhase.Locked, ticks[firstGimbal].State.Phase);
            Assert.Equal(0u, ticks[firstLost - 1].State.CoastTriggerCount);

            // Last Locked tick still sees the centroid inside the scan FOV and the gimbal pinned at the stop.
            KinematicTick lastLocked = ticks[firstLost - 1];
            Assert.True(lastLocked.Tone);
            Assert.Equal(IrSeekerPhase.Locked, lastLocked.State.Phase);
            Assert.True(lastLocked.Diag.GimbalAtLimit);
            Assert.InRange(BoresightAngleRad(in lastLocked.State), spec.GimbalLimitRad - 1e-6, spec.GimbalLimitRad + 1e-6);
            Assert.True(lastLocked.TargetThetaRad > spec.GimbalLimitRad, label + ": the target LOS is already beyond the mechanical stop on the last Locked tick.");
            Assert.InRange(lastLocked.TargetThetaRad - BoresightAngleRad(in lastLocked.State), 0.9 * spec.ScanFovRad, spec.ScanFovRad);
            Assert.True(lastLocked.Diag.Snr >= spec.TrackSnrThreshold, label + ": the last Locked tick still has a valid track SNR at the FOV edge.");

            // First Lost tick: tone false, phase Lost, track reset, estimate invalid, gimbal still at the stop.
            KinematicTick lost = ticks[firstLost];
            Assert.False(lost.Tone);
            Assert.Equal(IrSeekerPhase.Lost, lost.State.Phase);
            Assert.False(lost.Diag.Tone);
            Assert.False(lost.Est.Valid);
            Assert.Equal(default(OrdnanceTrackEstimate), lost.Est);
            Assert.Equal(0.0, lost.State.TrackIrradianceWm2);
            Assert.Equal(0.0, lost.State.TrackInstantIrradianceWm2);
            Assert.Equal(0.0, lost.State.TrackSnr);
            Assert.Equal(0.0, lost.State.LockTimeS);
            Assert.Equal(default(Vec3d), lost.State.LosDirWorld);
            Assert.InRange(BoresightAngleRad(in lost.State), spec.GimbalLimitRad - 1e-6, spec.GimbalLimitRad + 1e-6);
            Assert.True(lost.TargetThetaRad > spec.GimbalLimitRad + 0.9 * spec.ScanFovRad, label + ": target LOS at the Lost tick is at the pinned gimbal + scan-FOV edge, far beyond the stop.");
            Assert.True(lost.Diag.GimbalAtLimit == false, label + ": on the first Lost tick the track is already invalid before slew, so the per-tick flag is cleared.");

            // After the loss the gimbal stays parked at the mechanical stop for the remaining ticks.
            Assert.Equal(IrSeekerPhase.Lost, ticks[^1].State.Phase);
            Assert.InRange(BoresightAngleRad(in ticks[^1].State), spec.GimbalLimitRad - 1e-6, spec.GimbalLimitRad + 1e-6);

            // Control: a wider mechanical stop lets the same trajectory stay Locked well beyond the
            // default stop + scan FOV, with the gimbal traversing past the default limit.
            IrSeekerSpec wide = spec with { GimbalLimitRad = 1.4 };
            wide.Validate();
            KinematicTick[] control = RunTranslatingTarget(wide, 3000.0, 300.0, 2300);
            foreach (KinematicTick t in control)
            {
                Assert.False(t.Diag.GimbalAtLimit, label + " control: a 1.4 rad stop must not be reached on this trajectory.");
                Assert.Equal(IrSeekerPhase.Locked, t.State.Phase);
                Assert.True(t.Tone);
            }

            Assert.True(control[^1].TargetThetaRad > spec.GimbalLimitRad + spec.ScanFovRad + 0.05, label + " control must sweep well past the default stop + FOV.");
            Assert.True(BoresightAngleRad(in control[^1].State) > spec.GimbalLimitRad + 0.05, label + " control gimbal must traverse past the default stop.");
            Assert.Equal(0u, control[^1].State.CoastTriggerCount);
        }
    }

    [Fact]
    public void SlewSaturationOnFastCrossingBreaksLockOnGen2AndGen3WithoutDircmBeams()
    {
        // Real production Gen 2 / Gen 3 kernels, no DIRCM beams. Tail-on emitter at 1 km crossing
        // at 1500 m/s (1.5 rad/s initial LOS rate, larger than both MaxSlewRateRadps: 1.0472 for
        // Gen 2, 1.3090 for Gen 3). Measured before loss:
        //   Gen 2: Locked ticks 0..4; SlewSaturated true on Locked ticks 3..4 (SNR ~423, the track
        //     is bright and valid); gimbal reaches only 2.10 deg of its 51.57 deg stop; Lost tick 5
        //     when the target LOS is 4.29 deg and the lagging boresight (2.10 deg) leaves the
        //     centroid 2.19 deg outside the 2.006 deg scan FOV, zero admitted energy.
        //   Gen 3: Locked ticks 0..6; SlewSaturated true on Locked ticks 4..6 (SNR ~602); gimbal
        //     reaches only 3.98 deg of its 60 deg stop; Lost tick 7 at target LOS 5.99 deg with
        //     the boresight at 3.98 deg (2.01 deg outside the scan FOV, zero admitted energy).
        // GimbalAtLimit is never set and no IRCCM trigger/coast occurs: the loss is pure kinematic
        // slew saturation. The flag is reported on the Locked ticks; on the first Lost tick the
        // centroid has already left the gate so the track fails validity before slew is commanded
        // and the per-tick flag is cleared (kernel behaviour, recorded).
        IrSeekerSpec g2 = IrSeekerSpec.Default(IrSeekerKind.Gen2Rosette);
        IrSeekerSpec g3 = IrSeekerSpec.Default(IrSeekerKind.Gen3TwoColor);
        foreach ((string label, IrSeekerSpec spec, int expectedFirstSlew, int expectedSaturatedLocked, int expectedLost) in new[]
        {
            ("Gen2", g2, 3, 2, 5),
            ("Gen3", g3, 4, 3, 7),
        })
        {
            KinematicTick[] ticks = RunTranslatingTarget(spec, 1000.0, 1500.0, 20);
            int firstSlew = Array.FindIndex(ticks, t => t.Diag.SlewSaturated);
            int firstLost = Array.FindIndex(ticks, t => t.State.Phase == IrSeekerPhase.Lost);
            int saturatedLocked = 0;
            int saturatedTotal = 0;
            int gimbalTicks = 0;
            foreach (KinematicTick t in ticks)
            {
                Assert.False(t.Diag.IrccmBrightnessJump, label + ": fast crossing must not trip the brightness trigger.");
                Assert.False(t.Diag.IrccmCentroidJump, label + ": fast crossing must not trip the centroid trigger.");
                Assert.False(t.Diag.IrccmCoasting);
                Assert.Equal(0u, t.State.CoastTriggerCount);
                if (t.Diag.SlewSaturated)
                {
                    saturatedTotal++;
                    if (t.State.Phase == IrSeekerPhase.Locked)
                    {
                        saturatedLocked++;
                    }
                }

                if (t.Diag.GimbalAtLimit)
                {
                    gimbalTicks++;
                }
            }

            Assert.Equal(0, gimbalTicks);
            Assert.Equal(expectedFirstSlew, firstSlew);
            Assert.Equal(expectedSaturatedLocked, saturatedLocked);
            Assert.Equal(expectedSaturatedLocked, saturatedTotal);
            Assert.Equal(expectedLost, firstLost);
            Assert.True(firstSlew < firstLost, label + ": slew saturation must be observed while still Locked before the lock breaks.");
            Assert.True(ticks[firstSlew].Tone);
            Assert.Equal(IrSeekerPhase.Locked, ticks[firstSlew].State.Phase);
            Assert.True(ticks[firstSlew].Diag.Snr > 100.0, label + ": the target is bright; loss cannot be SNR starvation.");

            // Slew lag grows across the saturated Locked ticks and the gimbal stays far from its stop.
            KinematicTick lastLocked = ticks[firstLost - 1];
            Assert.True(lastLocked.Tone);
            Assert.Equal(IrSeekerPhase.Locked, lastLocked.State.Phase);
            Assert.True(lastLocked.Diag.SlewSaturated);
            Assert.True(lastLocked.Diag.Snr > 100.0);
            double lastOffset = lastLocked.TargetThetaRad - BoresightAngleRad(in lastLocked.State);
            Assert.InRange(lastOffset, 0.0, spec.ScanFovRad);
            Assert.True(lastOffset > spec.IrccmCentroidStepRad, label + ": the saturated slew leaves a large lag while still inside the gate.");
            Assert.True(BoresightAngleRad(in lastLocked.State) < 0.1, label + ": the gimbal is nowhere near its mechanical stop.");
            Assert.InRange(lastLocked.State.GimbalDirBody.Y, 0.0, 0.1);

            // First Lost tick: tone false, phase Lost, track reset, estimate invalid, centroid outside FOV.
            KinematicTick lost = ticks[firstLost];
            Assert.False(lost.Tone);
            Assert.Equal(IrSeekerPhase.Lost, lost.State.Phase);
            Assert.False(lost.Diag.Tone);
            Assert.False(lost.Est.Valid);
            Assert.Equal(default(OrdnanceTrackEstimate), lost.Est);
            Assert.Equal(0.0, lost.State.TrackIrradianceWm2);
            Assert.Equal(0.0, lost.State.TrackInstantIrradianceWm2);
            Assert.Equal(0.0, lost.State.TrackSnr);
            Assert.Equal(0.0, lost.State.LockTimeS);
            Assert.Equal(default(Vec3d), lost.State.LosDirWorld);
            double lostOffset = lost.TargetThetaRad - BoresightAngleRad(in lost.State);
            Assert.True(lostOffset > spec.ScanFovRad, label + ": the lagging boresight leaves the centroid outside the scan FOV at the Lost tick.");
            Assert.InRange(lostOffset, spec.ScanFovRad, spec.ScanFovRad + 0.01);
            Assert.True(lost.Diag.SlewSaturated == false, label + ": on the first Lost tick the centroid is already outside the gate so the per-tick flag is cleared.");
            Assert.InRange(BoresightAngleRad(in lost.State), 0.0, 0.1);

            // The break is permanent within this window: the seeker remains Lost with the gimbal frozen.
            Assert.Equal(IrSeekerPhase.Lost, ticks[^1].State.Phase);
            Assert.Equal(BoresightAngleRad(in lost.State), BoresightAngleRad(in ticks[^1].State), 12);
        }
    }

    [Fact]
    public void Gen2CentroidJumpAloneTriggersACoastWithoutAnyBrightnessJump()
    {
        // Synthetic dual-trigger unit test under the calibrated Gen 2 defaults (eta 1.2, baseline
        // tau 0.10 s, abruptness guard ratio 0.15). A second emitter at +1.9 deg from the tail
        // target burns steadily from acquisition with the same admitted MWIR energy as the
        // aircraft, so the tracked centroid sits at the blended direction (+0.95 deg) and total
        // energy ~2 e0. At tick 25 the offset emitter vanishes abruptly: in-gate energy FALLS
        // from ~2 e0 to e0 (raw step ratio 0.5, EMA ratio 0.5), so the EMA brightness gate
        // (sum > 1.2 * baseline) cannot fire and the raw-step excess is negative (a disappearance
        // is not an abrupt brightening), so the abruptness guard cannot fire either. The bright
        // centroid snaps from +0.95 deg back to the aircraft at 0 deg: a one-tick jump of
        // ~0.95 deg = 0.01658 rad (> 0.5 deg step), so only the centroid-jump branch triggers.
        IrSeekerSpec g2 = IrSeekerSpec.Default(IrSeekerKind.Gen2Rosette);
        Assert.Equal(1.2, g2.IrccmBrightnessJumpEta);
        Assert.Equal(0.10, g2.IrccmBrightnessBaselineTauS);
        Assert.Equal(0.15, g2.IrccmBrightnessMinStepRatio);
        RadiantPrimitive[] aircraft = Tail(3000.0);

        // Aircraft-only tracked energy e0 after 25 warm-up ticks at 3 km tail aspect (measured 2.29756e-5 W/m^2).
        IrSeekerState solo = IrSeekerKernel.InitializeState(in g2);
        double e0 = 0.0;
        for (int i = 0; i < 25; i++)
        {
            bool tone = StepCore(in g2, in solo, aircraft, ReadOnlySpan<DircmBeam>.Empty, NightEnv, i * Dt, out solo, out _, out IrSeekerDiagnostics d);
            Assert.True(tone);
            e0 = d.TrackedIrradianceWm2;
        }

        Assert.Equal(IrSeekerPhase.Locked, solo.Phase);
        Assert.InRange(e0, 2.2e-5, 2.4e-5);
        Assert.Equal(e0, solo.TrackInstantIrradianceWm2, 12);

        // Angular offset 1.9 deg to the right of the aircraft at ~3 km range: position (3000, 3000*tan(1.9deg), 5000).
        double offsetRad = 1.9 * Pi / 180.0;
        double offsetY = 3000.0 * Math.Tan(offsetRad);

        // Calibrate the offset emitter's intensity so its admitted tracked energy equals the
        // aircraft's e0 (the kernel contribution scales linearly with radiant intensity). A
        // throw-away trial tick from the warmed solo state gives the exact per-intensity energy.
        double trialIntensity = 400.0;
        RadiantPrimitive trialSource = new() { PositionM = new Vec3d(3000.0, offsetY, 5000.0), IntensitiesWsr = Bands((SpectralBand.MwirCont, trialIntensity)) };
        var trialPrims = new List<RadiantPrimitive>(aircraft) { trialSource }.ToArray();
        _ = StepCore(in g2, in solo, trialPrims, ReadOnlySpan<DircmBeam>.Empty, NightEnv, 25 * Dt, out _, out _, out IrSeekerDiagnostics trialDiag);
        double trialAdded = trialDiag.TrackedIrradianceWm2 - e0;
        Assert.InRange(trialAdded, 3.8e-5, 4.3e-5);
        double intensity = trialIntensity * e0 / trialAdded;
        RadiantPrimitive source = new() { PositionM = new Vec3d(3000.0, offsetY, 5000.0), IntensitiesWsr = Bands((SpectralBand.MwirCont, intensity)) };
        var both = new List<RadiantPrimitive>(aircraft) { source }.ToArray();

        // Phase 1: both emitters steady from tick 0. No trigger may fire; the tracked energy is ~2 e0
        // and the centroid direction is the energy-weighted mean of 0 deg and +1.9 deg.
        IrSeekerState state = IrSeekerKernel.InitializeState(in g2);
        double lastEnergy = 0.0;
        for (int i = 0; i < 25; i++)
        {
            bool tone = StepCore(in g2, in state, both, ReadOnlySpan<DircmBeam>.Empty, NightEnv, i * Dt, out state, out _, out IrSeekerDiagnostics d);
            Assert.True(tone);
            Assert.Equal(IrSeekerPhase.Locked, state.Phase);
            Assert.False(d.IrccmBrightnessJump, "A steady two-emitter scene must not trip the brightness trigger.");
            Assert.False(d.IrccmCentroidJump, "A steady two-emitter scene must not trip the centroid trigger.");
            Assert.Equal(0u, state.CoastTriggerCount);
            lastEnergy = d.TrackedIrradianceWm2;
        }

        Assert.InRange(lastEnergy, 1.9 * e0, 2.1 * e0);
        Assert.InRange(state.TrackInstantIrradianceWm2, 1.9 * e0, 2.1 * e0);
        Assert.InRange(state.TrackIrradianceWm2, 1.85 * e0, 2.15 * e0);
        double blendedOffsetRad = Math.Atan2(state.LosDirWorld.Y, state.LosDirWorld.X);
        Assert.InRange(blendedOffsetRad, 0.45 * offsetRad, 0.55 * offsetRad);
        double baselineBefore = state.TrackIrradianceWm2;
        double instantBefore = state.TrackInstantIrradianceWm2;

        // Phase 2: the offset emitter vanishes. Only the aircraft remains in the gate.
        bool jumpTone = StepCore(in g2, in state, aircraft, ReadOnlySpan<DircmBeam>.Empty, NightEnv, 25 * Dt, out IrSeekerState after, out OrdnanceTrackEstimate est, out IrSeekerDiagnostics jump);
        Assert.True(jumpTone);
        Assert.Equal(IrSeekerPhase.Coasting, after.Phase);
        Assert.True(jump.IrccmCoasting);
        Assert.True(jump.IrccmCentroidJump, "A ~0.95 deg one-tick centroid snap must trip the centroid-jump trigger.");
        Assert.False(jump.IrccmBrightnessJump, "Energy fell to half: neither the EMA brightness gate nor the raw abruptness guard may fire.");
        Assert.True(jump.CentroidJumpRad > g2.IrccmCentroidStepRad);
        Assert.True(double.IsFinite(jump.CentroidJumpRad) && jump.CentroidJumpRad > 0.016 && jump.CentroidJumpRad < 0.018,
            "The one-tick centroid jump should be ~0.0166 rad (0.95 deg), above the 0.5 deg step and below 0.05 rad; got " + jump.CentroidJumpRad.ToString("R", CultureInfo.InvariantCulture) + " rad.");

        // Energy fell: current raw tracked energy is the aircraft alone (~e0), the one-tick raw
        // step ratio is ~0.5 (< 1: downward) and the EMA ratio is also ~0.5, far below eta 1.2.
        // Both brightness conditions (EMA ratio > eta AND abrupt upward raw excess) therefore fail.
        double observedRatio = jump.TrackedIrradianceWm2 / e0;
        Assert.InRange(observedRatio, 0.95, 1.05);
        double rawStep = jump.TrackedIrradianceWm2 / instantBefore;
        Assert.InRange(rawStep, 0.45, 0.55);
        Assert.True(rawStep < 1.0, "A disappearing emitter is a downward step, not an abrupt brightening.");
        double rawExcess = jump.TrackedIrradianceWm2 - instantBefore;
        double emaExcess = jump.TrackedIrradianceWm2 - baselineBefore;
        Assert.True(rawExcess < 0.0 && emaExcess < 0.0, "Both the raw step and the EMA residual must be negative when energy falls.");
        Assert.False(rawExcess * baselineBefore > g2.IrccmBrightnessMinStepRatio * emaExcess * instantBefore, "The upward-step abruptness guard must fail for a downward energy step.");
        double emaRatio = jump.TrackedIrradianceWm2 / baselineBefore;
        Assert.InRange(emaRatio, 0.45, 0.55);
        Assert.True(emaRatio < g2.IrccmBrightnessJumpEta, "EMA energy ratio must stay far below eta so only the centroid branch can fire.");
        Assert.Equal(1u, after.CoastTriggerCount);
        Assert.True(jump.CoastRemainingS > 0.0);
        Assert.True(after.CoastRemainingS > 0.0 && after.CoastRemainingS < g2.IrccmCoastDurationS + 1e-9);
        Assert.True(est.Valid);
        Assert.True(est.LosDirWorld.X > 0.99);
        Assert.Equal(0.0, after.PostCoastHoldS);
        IrSeekerKernel.ValidateState(in after, in g2);

        // Coast memory = the clean blended-LOS rate just before the jump (both sources static, so ~0).
        double memRate = Math.Sqrt((after.CoastRateMemoryWorldRadps.X * after.CoastRateMemoryWorldRadps.X) + (after.CoastRateMemoryWorldRadps.Y * after.CoastRateMemoryWorldRadps.Y) + (after.CoastRateMemoryWorldRadps.Z * after.CoastRateMemoryWorldRadps.Z));
        Assert.True(memRate < 1e-3);
    }

    [Fact]
    public void Gen2SternAfterburnerIsTrackedTightlyAndNotSeducedByMtvFlare()
    {
        IrSeekerSpec g2 = IrSeekerSpec.Default(IrSeekerKind.Gen2Rosette);
        // Pure stern chase, full afterburner, Mach 0.9, sensor stationary 6 km behind.
        var sc = new FlareScenario
        {
            Spec = g2,
            R0 = 6000.0,
            HeadingDeg = 0.0,
            Mach = 0.9,
            Ab = true,
            FlareEnabled = false,
            EndS = 2.0,
        };
        FlareOutcome pure = RunFlareScenario(sc);
        Assert.True(pure.EverLocked);
        Assert.Equal(0.0, pure.FirstLockT, 12);
        Assert.True(pure.ToneFinal);
        Assert.Equal("Locked", pure.FinalPhase);
        Assert.Equal(0, pure.CoastTriggers);
        Assert.Equal(0, pure.BrightTriggers);
        Assert.Equal(0, pure.CentTriggers);
        Assert.True(pure.MaxErrAircraftDeg < 0.05, "Stern AB tracking error must stay tiny; got " + pure.MaxErrAircraftDeg.ToString("R", CultureInfo.InvariantCulture) + " deg.");
        Assert.Equal("Locked", pure.FinalPhase);

        // Same stern AB target releases one MTV flare at 0.8 s with lateral ejection: the flare separates by
        // >0.5 deg but the AB aircraft dominates the MWIR rosette, neither IRCCM trigger fires, and the
        // estimate stays on the aircraft.
        sc.FlareEnabled = true;
        sc.ReleaseS = 0.8;
        sc.EjectWorld = new Vec3d(-30.0, -60.0, -10.0);
        sc.EndS = 2.6;
        FlareOutcome withFlare = RunFlareScenario(sc);
        Assert.True(withFlare.ToneFinal);
        Assert.Equal("Locked", withFlare.FinalPhase);
        Assert.True(withFlare.Survived);
        Assert.False(withFlare.Captured);
        Assert.Equal(0, withFlare.CoastTriggers);
        Assert.Equal(0, withFlare.BrightTriggers);
        Assert.Equal(0, withFlare.CentTriggers);
        Assert.True(withFlare.ErrAircraftDeg < 0.1);
        Assert.True(withFlare.MaxErrAircraftDeg < 0.1);
        Assert.True(withFlare.ErrFlareDeg > 0.3, "The flare must have separated enough to be visible as a distinct source.");
    }

    [Fact]
    public void Gen1ReticleSingleMtvFlareIsCapturedInAtLeastNinetyOfOneHundredVariedReleases()
    {
        // Reticle AM seeker, no IRCCM: rear-quarter MIL target (heading 30-40 deg, R0 2200-3000 m),
        // one physical MTV flare released at 0.35-0.85 s with lateral ejection of 45-90 m/s.
        IrSeekerSpec g1 = IrSeekerSpec.Default(IrSeekerKind.Gen1Reticle);
        var rng = new Random(12345);
        int captured = 0, survived = 0, lost = 0, everLocked = 0;
        for (int run = 0; run < 100; run++)
        {
            double heading = 30.0 + (rng.NextDouble() * 10.0);
            double release = 0.35 + (rng.NextDouble() * 0.5);
            double r0 = 2200.0 + (rng.NextDouble() * 800.0);
            double ejectX = -30.0 + (rng.NextDouble() * 40.0);
            double ejectY = -(45.0 + (rng.NextDouble() * 45.0));
            double ejectZ = -15.0 + (rng.NextDouble() * 15.0);
            var sc = new FlareScenario
            {
                Spec = g1,
                R0 = r0,
                HeadingDeg = heading,
                Mach = 0.85,
                Ab = false,
                ReleaseS = release,
                EjectWorld = new Vec3d(ejectX, ejectY, ejectZ),
                FlareName = "mtv",
                EndS = 2.6,
                TruthSwir = true,
            };
            FlareOutcome r = RunFlareScenario(sc);
            if (r.Captured)
            {
                captured++;
            }
            else if (r.Survived)
            {
                survived++;
            }
            else
            {
                lost++;
            }

            if (r.EverLocked)
            {
                everLocked++;
            }
        }

        Assert.Equal(100, captured + survived + lost);
        Assert.True(captured >= 90, "A reticle seeker without IRCCM must be captured by a single MTV flare in >= 90% of runs; got " + captured.ToString(CultureInfo.InvariantCulture) + "/100.");
        Assert.True(everLocked >= 95, "The seeker should establish a tone in nearly every run; got " + everLocked.ToString(CultureInfo.InvariantCulture) + "/100.");
        Assert.True(lost <= 5, "Lost-lock count should be small; got " + lost.ToString(CultureInfo.InvariantCulture) + "/100.");
    }

    // =====================================================================================
    // Diagnostics finiteness, masking and Tone/estimate consistency
    // =====================================================================================

    [Fact]
    public void DiagnosticsAreFiniteMaskedAndConsistentWithPhaseAndEstimateAcrossModes()
    {
        IrSeekerSpec g1 = IrSeekerSpec.Default(IrSeekerKind.Gen1Reticle);
        IrSeekerSpec g2 = IrSeekerSpec.Default(IrSeekerKind.Gen2Rosette);
        IrSeekerSpec g3 = IrSeekerSpec.Default(IrSeekerKind.Gen3TwoColor);
        IrSeekerSpec g3Uv = IrSeekerSpec.Default(IrSeekerKind.Gen3TwoColor, IrSeekerMode.TwoColorNearUv);
        var cases = new (string Label, IrSeekerSpec Spec, RadiantPrimitive[] Prims, OpticalEnvironment Env, int Ticks)[]
        {
            ("Gen1 tail night", g1, Tail(3000.0), NightEnv, 20),
            ("Gen1 searching empty sky", g1, Array.Empty<RadiantPrimitive>(), NightEnv, 20),
            ("Gen2 tail night", g2, Tail(3000.0), NightEnv, 20),
            ("Gen2 head day", g2, Head(3000.0), DayEnv, 20),
            ("Gen2 searching empty sky", g2, Array.Empty<RadiantPrimitive>(), NightEnv, 20),
            ("Gen3 ratio tail night", g3, Tail(3000.0), NightEnv, 20),
            ("Gen3 ratio mtv-only (all rejected)", g3, new[] { FlarePrim("mtv", new Vec3d(2000.0, 0.0, 5000.0), default, 2.0) }, NightEnv, 20),
            ("Gen3 NearUV head day", g3Uv, Head(8000.0), DayEnv, 20),
            ("Gen3 NearUV uvflare day (all rejected)", g3Uv, new[] { FlarePrim("uvmtv", new Vec3d(3000.0, 0.0, 5000.0), default, 2.0) }, DayEnv, 20),
            ("Gen3 fallback tail night", g3Uv, Tail(4000.0), NightEnv, 20),
        };

        foreach ((string label, IrSeekerSpec spec, RadiantPrimitive[] prims, OpticalEnvironment env, int ticks) in cases)
        {
            _ = label;
            ProbeTick[] run = ProbeTicks(spec, prims, ticks, env);
            bool sawTone = false;
            bool sawNoTone = false;
            bool sawRejection = false;
            for (int i = 0; i < run.Length; i++)
            {
                ProbeTick tick = run[i];
                IrSeekerState s = tick.State;
                IrSeekerDiagnostics d = tick.Diag;
                OrdnanceTrackEstimate e = tick.Est;
                IrSeekerKernel.ValidateState(in s, in spec);

                // Every numeric diagnostic must be finite and nonnegative where physically required.
                Assert.True(double.IsFinite(d.Snr) && d.Snr >= 0.0);
                Assert.True(double.IsFinite(d.MwirIrradianceWm2));
                Assert.True(double.IsFinite(d.SwirIrradianceWm2));
                Assert.True(double.IsFinite(d.NearUvContrastWm2));
                Assert.True(double.IsFinite(d.Ratio) && d.Ratio >= 0.0);
                Assert.True(double.IsFinite(d.CoastRemainingS) && d.CoastRemainingS >= 0.0);
                Assert.True(double.IsFinite(d.EffectiveNei) && d.EffectiveNei > 0.0);
                Assert.True(double.IsFinite(d.JamIrradianceWm2) && d.JamIrradianceWm2 >= 0.0);
                Assert.True(double.IsFinite(d.TrackedIrradianceWm2) && d.TrackedIrradianceWm2 >= 0.0);
                Assert.True(double.IsFinite(d.LampPullIrradianceWm2) && d.LampPullIrradianceWm2 >= 0.0);
                Assert.True(double.IsFinite(d.CentroidJumpRad) && d.CentroidJumpRad >= 0.0);
                Assert.InRange(d.PrimitivesInField, 0, int.MaxValue);
                Assert.InRange(d.SpectralRejectedPrimitives, 0, int.MaxValue);
                Assert.Equal(s.CoastTriggerCount, d.CoastTriggerCount);
                Assert.True(double.IsFinite(s.TrackInstantIrradianceWm2) && s.TrackInstantIrradianceWm2 >= 0.0);

                // Tone, phase and estimate are locked together.
                Assert.Equal(tick.Tone, d.Tone);
                Assert.Equal(tick.Tone, e.Valid);
                Assert.Equal(tick.Tone, s.Phase is IrSeekerPhase.Locked or IrSeekerPhase.Coasting);
                if (tick.Tone)
                {
                    sawTone = true;
                    Assert.True(s.Phase is IrSeekerPhase.Locked or IrSeekerPhase.Coasting);
                    Assert.True(s.TrackInstantIrradianceWm2 > 0.0, "A tracked state must carry the raw previous-tick in-gate energy.");
                    double n = Math.Sqrt((e.LosDirWorld.X * e.LosDirWorld.X) + (e.LosDirWorld.Y * e.LosDirWorld.Y) + (e.LosDirWorld.Z * e.LosDirWorld.Z));
                    Assert.InRange(n, 0.999999, 1.000001);
                    Assert.True(double.IsFinite(e.ClosingSpeedMps));
                    Assert.True(double.IsFinite(e.LosRateRadpsWorld.X) && double.IsFinite(e.LosRateRadpsWorld.Y) && double.IsFinite(e.LosRateRadpsWorld.Z));
                }
                else
                {
                    sawNoTone = true;
                    Assert.True(s.Phase is IrSeekerPhase.Searching or IrSeekerPhase.Lost);
                    Assert.Equal(default(OrdnanceTrackEstimate), e);
                    Assert.Equal(0.0, s.TrackIrradianceWm2);
                    Assert.Equal(0.0, s.TrackInstantIrradianceWm2);
                    Assert.Equal(0.0, s.TrackSnr);
                    Assert.Equal(0.0, s.LockTimeS);
                    Assert.Equal(0.0, s.LosDirWorld.X);
                    Assert.Equal(0.0, s.LosDirWorld.Y);
                    Assert.Equal(0.0, s.LosDirWorld.Z);
                }

                Assert.Equal(s.Phase == IrSeekerPhase.Coasting, d.IrccmCoasting);
                Assert.Equal(s.Phase == IrSeekerPhase.Coasting ? s.CoastRemainingS : 0.0, d.CoastRemainingS);
                if (d.SpectralRejectedPrimitives > 0)
                {
                    sawRejection = true;
                }

                // Trigger flags are only meaningful while Locked; they must never be set while Searching/Lost/Coasting.
                if (s.Phase != IrSeekerPhase.Locked)
                {
                    Assert.False(d.IrccmBrightnessJump);
                    Assert.False(d.IrccmCentroidJump);
                }

                // Mode/channel masking per generation.
                if (spec.Kind == IrSeekerKind.Gen1Reticle)
                {
                    Assert.Equal(IrSeekerMode.ReticleAm, d.Mode);
                    Assert.Equal(0.0, d.MwirIrradianceWm2);
                    Assert.Equal(0.0, d.Ratio);
                    Assert.Equal(0.0, d.NearUvContrastWm2);
                    Assert.Equal(0, d.SpectralRejectedPrimitives);
                    Assert.False(d.Dazzled);
                    Assert.False(d.SunExcluded);
                    Assert.Equal(0.0, d.CoastRemainingS);
                    Assert.False(d.IrccmCoasting || d.IrccmBrightnessJump || d.IrccmCentroidJump);
                }
                else if (spec.Kind == IrSeekerKind.Gen2Rosette)
                {
                    Assert.Equal(IrSeekerMode.RosetteFm, d.Mode);
                    Assert.Equal(0.0, d.SwirIrradianceWm2);
                    Assert.Equal(0.0, d.Ratio);
                    Assert.Equal(0.0, d.NearUvContrastWm2);
                    Assert.Equal(0, d.SpectralRejectedPrimitives);
                    Assert.False(d.Dazzled);
                    Assert.False(d.SunExcluded);
                    double expectedEffectiveNei = s.CoolantExhausted
                        ? spec.UncooledNoiseEquivalentIrradianceWm2
                        : spec.NoiseEquivalentIrradianceWm2;
                    Assert.Equal(expectedEffectiveNei, d.EffectiveNei);
                }
                else
                {
                    Assert.True(d.Mode is IrSeekerMode.TwoColorRatio or IrSeekerMode.TwoColorNearUv or IrSeekerMode.RosetteFallback);
                    if (d.Mode == IrSeekerMode.TwoColorRatio)
                    {
                        Assert.Equal(0.0, d.NearUvContrastWm2);
                    }

                    Assert.False(d.Dazzled);
                    Assert.False(d.SunExcluded);
                }
            }

            // Each case is chosen so that its expected tone regime is exercised.
            bool expectTone = spec.Kind switch
            {
                IrSeekerKind.Gen1Reticle => prims.Length > 0,
                IrSeekerKind.Gen2Rosette => prims.Length > 0,
                _ => !(prims.Length == 1 && prims[0].IntensitiesWsr[(int)SpectralBand.NearUv] > 0.0 && ReferenceEquals(env, DayEnv)),
            };
            if (spec.Kind == IrSeekerKind.Gen3TwoColor && prims.Length == 1)
            {
                // MTV-only (day or night ratio mode) is rejected; uvmtv in daylight is rejected; uvmtv at night is tracked.
                expectTone = false;
            }

            Assert.True(expectTone ? sawTone : sawNoTone, "Unexpected tone regime for case " + label + ".");
            if (label == "Gen3 ratio mtv-only (all rejected)" || label == "Gen3 NearUV uvflare day (all rejected)")
            {
                Assert.True(sawRejection, "Gen3 cases with a flare should exercise the spectral gate rejection path.");
            }
        }
    }
}
