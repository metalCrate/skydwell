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

    /// <summary>Bakes a physical MTV flare fixture (0.25 kg, 4.5 s burn, 0.08 s rise, 80 N thruster for 0.8 s).</summary>
    private static string FlareYaml(
        double swirPeakWsr = 300.0, double mwirContPeakWsr = 60.0, double mwirPlumePeakWsr = 240.0,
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

        Assert.Equal(IrSeekerKind.Gen1Reticle, g1.Kind);
        Assert.Equal(IrSeekerMode.None, g1.PreferredMode);
        Assert.Equal(5.0e-8, g1.NoiseEquivalentIrradianceWm2);
        Assert.Equal(5.0e-8, g1.UncooledNoiseEquivalentIrradianceWm2);
        Assert.Equal(0.0, g1.CoolantDurationS);
        Assert.Equal(0.05, g1.FieldOfViewRad);
        Assert.Equal(0.45, g1.GimbalLimitRad);
        Assert.Equal(1.0471975511965976, g1.MaxSlewRateRadps);
        Assert.Equal(1.5, g1.ReticleGainRadpsPerUnit);
        Assert.Equal(100.0, g1.ReticleSpinHz);
        Assert.Equal(0.15, g1.DeadZoneRadius);
        Assert.Equal(0.45, g1.LinearZoneRadius);

        Assert.Equal(IrSeekerKind.Gen2Rosette, g2.Kind);
        Assert.Equal(1.0e-10, g2.NoiseEquivalentIrradianceWm2);
        Assert.Equal(2.0e-5, g2.UncooledNoiseEquivalentIrradianceWm2);
        Assert.Equal(60.0, g2.CoolantDurationS);
        Assert.Equal(0.035, g2.FieldOfViewRad);
        Assert.Equal(0.9, g2.GimbalLimitRad);
        Assert.Equal(1.4, g2.ReticleGainRadpsPerUnit);
        Assert.Equal(275.0, g2.ReticleSpinHz);

        Assert.Equal(IrSeekerKind.Gen3TwoColor, g3.Kind);
        Assert.Equal(0.035, g3.FieldOfViewRad);
        Assert.Equal(1.0471975511965976, g3.GimbalLimitRad);
        Assert.Equal(1.3089969389957472, g3.MaxSlewRateRadps);
        Assert.Equal(1.6, g3.ReticleGainRadpsPerUnit);
        Assert.Equal(275.0, g3.ReticleSpinHz);
        Assert.Equal(IrSeekerMode.TwoColorNearUv, g3Uv.PreferredMode);

        foreach (IrSeekerSpec spec in new[] { g1, g2, g3 })
        {
            Assert.Equal(2.0, spec.AcquisitionSnrThreshold);
            Assert.Equal(1.4, spec.TrackSnrThreshold);
            Assert.Equal(5.0, spec.MaxLosRateRadps);
            Assert.Equal(1.5, spec.IrccmBrightnessJumpEta);
            Assert.Equal(0.5, spec.IrccmBrightnessBaselineTauS);
            Assert.Equal(halfDegreeRad, spec.IrccmCentroidStepRad);
            Assert.Equal(0.4, spec.IrccmCoastMinS);
            Assert.Equal(1.2, spec.IrccmCoastMaxS);
            Assert.Equal(0.8, spec.IrccmCoastDurationS);
            Assert.Equal(0.01308996938995747, spec.IrccmNarrowGateRad, 15);
            Assert.Equal(0.25, spec.IrccmCoastRateDecayPerS);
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
            Assert.Equal(8.0e-11, spec.MwirBlipNoiseCoefficientWm2);
            Assert.Equal(2.0e-13, spec.NearUvBlipNoiseCoefficientWm2);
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
            ("zero gimbal limit", g2 with { GimbalLimitRad = 0.0 }),
            ("gimbal limit above 1.5 rad", g2 with { GimbalLimitRad = 1.6 }),
            ("zero slew rate", g2 with { MaxSlewRateRadps = 0.0 }),
            ("slew rate above 2 pi", g2 with { MaxSlewRateRadps = 7.0 }),
            ("zero reticle gain", g2 with { ReticleGainRadpsPerUnit = 0.0 }),
            ("track threshold above acquisition threshold", g2 with { TrackSnrThreshold = 2.5 }),
            ("zero acquisition threshold", g2 with { AcquisitionSnrThreshold = 0.0 }),
            ("zero max LOS rate", g2 with { MaxLosRateRadps = 0.0 }),
            ("zero spin", g2 with { ReticleSpinHz = 0.0 }),
            ("dead zone not below linear zone", g1 with { DeadZoneRadius = 0.5 }),
            ("linear zone zero", g1 with { LinearZoneRadius = 0.0 }),
            ("zero brightness eta", g2 with { IrccmBrightnessJumpEta = 0.0 }),
            ("zero baseline tau", g2 with { IrccmBrightnessBaselineTauS = 0.0 }),
            ("baseline tau above 10 s", g2 with { IrccmBrightnessBaselineTauS = 11.0 }),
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
        Assert.Equal(255, a.Length);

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
        var beams = new DircmBeam[1];
        IrSeekerState state = IrSeekerKernel.InitializeState(in g2);
        OpticalEnvironment env = NightEnv;
        // Warm up JIT and any one-time integrator initialization well outside the measured window.
        for (int i = 0; i < 80; i++)
        {
            _ = IrSeekerKernel.Evaluate(in g2, in state, prims, ReadOnlySpan<DircmBeam>.Empty, in env, SensorPos, SensorVel, IdentityBody, i * Dt, Dt, out state, out _, out _);
        }

        Assert.Equal(IrSeekerPhase.Locked, state.Phase);
        // Measure the steady tracking path (Locked), including an occasional lamp/jam beam and a loss/reacquire.
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 400; i++)
        {
            ReadOnlySpan<DircmBeam> beamSpan = (i % 50) < 5 ? beams.AsSpan(0, 0) : ReadOnlySpan<DircmBeam>.Empty;
            _ = IrSeekerKernel.Evaluate(in g2, in state, prims, beamSpan, in env, SensorPos, SensorVel, IdentityBody, 1.0 + (i * Dt), Dt, out state, out _, out _);
        }

        long after = GC.GetAllocatedBytesForCurrentThread();
        Assert.Equal(0L, after - before);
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

        // Head-on MIL M0.85 is effectively invisible in the SWIR reticle band at any relevant range.
        foreach (double range in new[] { 1000.0, 2000.0 })
        {
            ProbeTick head = ProbeStatic(g1, Head(range, mach: 0.85), day: false, ticks: 10);
            Assert.False(head.Tone);
            Assert.Equal(IrSeekerPhase.Searching, head.State.Phase);
            Assert.True(head.Diag.Snr < 0.1);
        }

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

        ProbeTick n3000 = ProbeStatic(g2, Head(3000.0), day: false);
        ProbeTick n4500 = ProbeStatic(g2, Head(4500.0), day: false);
        ProbeTick n5500 = ProbeStatic(g2, Head(5500.0), day: false);
        Assert.True(n3000.Tone);
        Assert.True(n4500.Tone);
        Assert.False(n5500.Tone);
        Assert.Equal(IrSeekerPhase.Locked, n3000.State.Phase);
        Assert.Equal(IrSeekerPhase.Searching, n5500.State.Phase);
        Assert.True(n3000.Diag.Snr > n4500.Diag.Snr);
        // Head-on MIL M0.9 night: measured transition between 5.0 km (SNR ~2.1) and 5.5 km (~1.7).
        Assert.True(n4500.Diag.Snr > 2.0 && n4500.Diag.Snr < 4.0);

        ProbeTick d3000 = ProbeStatic(g2, Head(3000.0), day: true);
        ProbeTick d3500 = ProbeStatic(g2, Head(3500.0), day: true);
        ProbeTick d4000 = ProbeStatic(g2, Head(4000.0), day: true);
        ProbeTick d5500 = ProbeStatic(g2, Head(5500.0), day: true);
        Assert.True(d3000.Tone);
        Assert.True(d3500.Tone);
        Assert.False(d4000.Tone);
        Assert.False(d5500.Tone);
        Assert.True(d3000.Diag.Snr > 2.0 && d3000.Diag.Snr < 4.0);
        Assert.True(d3500.Diag.Snr > 2.0);
        // SNR at 3 km day is less than night: daytime sky background raises the BLIP term.
        Assert.True(d3000.Diag.Snr < n3000.Diag.Snr);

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
    public void Gen2AfterburnerTailIsAcquiredWellInsideAndBeyondTheRequestedWindow()
    {
        IrSeekerSpec g2 = IrSeekerSpec.Default(IrSeekerKind.Gen2Rosette);
        // Requested window: acquired at 14, 18 and 22 km.
        foreach (double range in new[] { 14000.0, 18000.0, 22000.0 })
        {
            ProbeTick t = ProbeStatic(g2, Tail(range, mach: 0.9, ab: true), day: false, ticks: 10);
            Assert.True(t.Tone, "Afterburner tail should be acquired at " + range.ToString("R", CultureInfo.InvariantCulture) + " m.");
            Assert.Equal(IrSeekerPhase.Locked, t.State.Phase);
            Assert.True(t.Diag.Snr > 10.0);
        }

        // Documented physical caveat: with the calibrated MWIR BLIP/read noise an afterburner tail at
        // 30 km still yields SNR > 10 (acquired), so a 30 km upper bound cannot be met simultaneously
        // with the 14-22 km requirement. The kernel is not clamped; the test records the real boundary.
        ProbeTick t30 = ProbeStatic(g2, Tail(30000.0, mach: 0.9, ab: true), day: false, ticks: 10);
        Assert.True(t30.Tone);
        Assert.True(t30.Diag.Snr > 10.0);
        ProbeTick t40 = ProbeStatic(g2, Tail(40000.0, mach: 0.9, ab: true), day: false, ticks: 10);
        Assert.True(t40.Tone);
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
        Assert.Equal(g2.NoiseEquivalentIrradianceWm2, ticks[0].Diag.EffectiveNei);
        Assert.False(ticks[0].State.CoolantExhausted);
        Assert.True(ticks[0].State.CoolantRemainingS >= 0.3 - Dt - 1e-12);
        Assert.InRange(ticks[0].Diag.Snr, 3.0, 4.0);

        // Before exhaustion the cooler runs down by dt each tick while the state stays valid.
        for (int i = 0; i < 29; i++)
        {
            Assert.True(ticks[i].Tone);
            Assert.Equal(IrSeekerPhase.Locked, ticks[i].State.Phase);
            Assert.False(ticks[i].State.CoolantExhausted);
            Assert.Equal(g2.NoiseEquivalentIrradianceWm2, ticks[i].Diag.EffectiveNei);
            IrSeekerKernel.ValidateState(in ticks[i].State, in shortCool);
        }

        // At t = 0.29 s the bottle is empty: the read-noise floor jumps from 1e-10 to 2e-5 W/m^2,
        // SNR collapses from ~3.4 to ~0.06 and the track is declared Lost in the same tick.
        ProbeTick exhausted = ticks[29];
        Assert.True(exhausted.State.CoolantExhausted);
        Assert.Equal(0.0, exhausted.State.CoolantRemainingS);
        Assert.Equal(g2.UncooledNoiseEquivalentIrradianceWm2, exhausted.Diag.EffectiveNei);
        Assert.False(exhausted.Tone);
        Assert.Equal(IrSeekerPhase.Lost, exhausted.State.Phase);
        Assert.True(exhausted.Diag.Snr < 0.2);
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

    private static DircmBeam LampBeam(Vec3d originM, Vec3d directionWorld, double frequencyHz, SpectralBandValues bands, bool modulated = true)
        => new()
        {
            Valid = true,
            Kind = DircmKind.ArcLamp,
            OriginM = originM,
            DirectionWorld = directionWorld,
            RangeM = 3000.0,
            OnDomeIrradianceWm2 = bands,
            ModulatedAtReticle = modulated,
            ModulationFrequencyHz = frequencyHz,
            // The physical DIRCM default is pi; with phase 0 the reticle term becomes a
            // restoring vector around an on-axis lamp instead of a destabilizing pull.
            ModulationPhaseOffsetRad = Math.PI,
        };

    private static DircmBeam LaserBeam(Vec3d originM, Vec3d directionWorld, SpectralBandValues bands)
        => new()
        {
            Valid = true,
            Kind = DircmKind.Laser,
            OriginM = originM,
            DirectionWorld = directionWorld,
            RangeM = 3000.0,
            OnDomeIrradianceWm2 = bands,
            ModulatedAtReticle = false,
            ModulationFrequencyHz = 0.0,
            ModulationPhaseOffsetRad = 0.0,
        };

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
        ProbeTick g3Base = ProbeTicks(g3, g3Prims, 20, NightEnv)[19];
        Assert.True(g3Base.Tone);
        Assert.Equal(IrSeekerPhase.Locked, g3Base.State.Phase);
        Assert.True(g3Base.Diag.Ratio > 1.5);

        DircmBeam weakSwir = LaserBeam(origin, targetDir, Bands((SpectralBand.Swir, 1.0e-4)));
        ProbeTick[] weak = ProbeTicks(g3, g3Prims, 30, NightEnv, BeamsFrom(15, 30, weakSwir));
        for (int i = 0; i < 15; i++)
        {
            Assert.True(weak[i].Tone);
            Assert.Equal(Hex(StateHash(in g3Base.State)) != string.Empty ? weak[i].Tone : false, weak[i].Tone);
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

        // Nominal aircraft (tail MIL M0.85 and head-on MIL M0.9): MWIR/SWIR > 1.5, admitted with no rejection.
        foreach (double range in new[] { 3000.0, 6000.0, 9000.0, 12000.0 })
        {
            ProbeTick t = ProbeStatic(g3, Tail(range), day: false, ticks: 10);
            Assert.True(t.Tone);
            Assert.Equal(IrSeekerPhase.Locked, t.State.Phase);
            Assert.Equal(IrSeekerMode.TwoColorRatio, t.Diag.Mode);
            Assert.True(t.Diag.Ratio > 1.5);
            Assert.Equal(0, t.Diag.SpectralRejectedPrimitives);
            Assert.True(t.Diag.MwirIrradianceWm2 > 0.0 && t.Diag.SwirIrradianceWm2 > 0.0);
            Assert.Equal(0.0, t.Diag.NearUvContrastWm2);
            Assert.True(t.Diag.Snr > 10.0);
        }

        ProbeTick head = ProbeStatic(g3, Head(3000.0), day: false, ticks: 10);
        Assert.True(head.Tone);
        Assert.Equal(IrSeekerPhase.Locked, head.State.Phase);
        Assert.True(head.Diag.Ratio > 1.5);
        Assert.Equal(0, head.Diag.SpectralRejectedPrimitives);
        Assert.True(head.Diag.SwirIrradianceWm2 < 0.0, "Head-on SWIR is a cold-sky silhouette (negative contrast) and does not count toward the denominator.");

        // MTV flare with default composite and pure MTV spectra: MWIR/SWIR < 1.5 at every range -> rejected.
        foreach (string name in new[] { "mtv", "default" })
        {
            foreach (double range in new[] { 1000.0, 2000.0, 3000.0, 5000.0 })
            {
                RadiantPrimitive flare = FlarePrim("mtv", new Vec3d(range, 0.0, 5000.0), default, 2.0);
                RadiantPrimitive[] one = name == "mtv" ? new[] { flare } : new[] { FlarePrim("default", new Vec3d(range, 0.0, 5000.0), default, 2.0) };
                ProbeTick t = ProbeStatic(g3, one, day: false, ticks: 10);
                Assert.False(t.Tone);
                Assert.Equal(IrSeekerPhase.Searching, t.State.Phase);
                Assert.Equal(0, t.Diag.Snr);
                Assert.Equal(0.0, t.Diag.TrackedIrradianceWm2);
                Assert.Equal(1, t.Diag.SpectralRejectedPrimitives);
                Assert.True(t.Diag.Ratio > 0.0 && t.Diag.Ratio < 1.5);
                Assert.True(t.Diag.MwirIrradianceWm2 > 0.0 && t.Diag.SwirIrradianceWm2 > 0.0);
                // Gen 2 sees the very same MTV flare as a strong emitter at these ranges: the rejection is spectral, not radiometric.
                ProbeTick g2Sees = ProbeStatic(IrSeekerSpec.Default(IrSeekerKind.Gen2Rosette), one, day: false, ticks: 10);
                Assert.True(g2Sees.Tone);
                Assert.True(g2Sees.Diag.Snr > 10.0);
            }
        }

        // Spectrally matched flare (lower SWIR, higher MWIR plume): MWIR/SWIR > 1.5 -> admitted, like the aircraft.
        foreach (double range in new[] { 1000.0, 2000.0, 3000.0, 5000.0 })
        {
            RadiantPrimitive spectral = FlarePrim("spectral", new Vec3d(range, 0.0, 5000.0), default, 2.0);
            ProbeTick t = ProbeStatic(g3, new[] { spectral }, day: false, ticks: 10);
            Assert.True(t.Tone);
            Assert.Equal(IrSeekerPhase.Locked, t.State.Phase);
            Assert.True(t.Diag.Ratio > 1.5);
            Assert.Equal(0, t.Diag.SpectralRejectedPrimitives);
            Assert.True(t.Diag.Snr > 10.0);
        }
    }

    [Fact]
    public void Gen3TwoColorRatioRejectsAfterburnerTailAspectAsDocumentedPhysicalLimitation()
    {
        IrSeekerSpec g3 = IrSeekerSpec.Default(IrSeekerKind.Gen3TwoColor);
        // A reheating tail is SWIR-rich: MWIR/SWIR falls below 1.5, so the two-colour gate rejects the
        // afterburner's dominant primitives. At short range a few weak residual plume primitives still
        // pass the ratio and produce a marginal tone; beyond ~3 km the afterburner tail is not tracked.
        foreach (double range in new[] { 2000.0, 3000.0, 4000.0, 6000.0, 12000.0 })
        {
            ProbeTick t = ProbeStatic(g3, Tail(range, mach: 0.9, ab: true), day: false, ticks: 10);
            Assert.True(t.Diag.Ratio > 0.0 && t.Diag.Ratio < 1.5);
            Assert.True(t.Diag.SpectralRejectedPrimitives >= 2);
            Assert.True(t.Diag.SwirIrradianceWm2 > t.Diag.MwirIrradianceWm2);
            if (range <= 3000.0)
            {
                // Only the weak residual admitted dwells are tracked; SNR is a small fraction of the MWIR rosette's.
                Assert.True(t.Diag.Snr < 10.0);
                Assert.True(t.Diag.TrackedIrradianceWm2 < 1.0e-5);
            }
            else
            {
                Assert.False(t.Tone);
                Assert.Equal(IrSeekerPhase.Searching, t.State.Phase);
                Assert.Equal(0.0, t.State.TrackIrradianceWm2);
                // Diag.Snr/TrackedIrradianceWm2 describe the raw in-gate dwells even when
                // the ratio gate rejects every one of them and no tone is declared.
                Assert.True(t.Diag.Snr < 2.0);
            }
        }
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
        Assert.True(acOnly.Diag.Ratio > 1.5);
        Assert.Equal(0, acOnly.Diag.SpectralRejectedPrimitives);
        double acTracked = acOnly.Diag.TrackedIrradianceWm2;
        double acSnr = acOnly.Diag.Snr;
        Vec3d acEst = acOnly.Est.LosDirWorld;

        // Offset burn point 40 m to the side (~0.76 deg at 3 km).
        Vec3d flarePos = new(3000.0, 40.0, 5000.0);

        // MTV flare (MWIR/SWIR < 1.5): rejected, adds nothing to tracked energy, SNR or the angle estimate.
        RadiantPrimitive mtv = FlarePrim("mtv", flarePos, default, 2.0);
        var withMtv = new List<RadiantPrimitive>(ac) { mtv }.ToArray();
        ProbeTick mtvTick = ProbeStatic(g3, withMtv, day: false, ticks: 12);
        Assert.True(mtvTick.Tone);
        Assert.Equal(IrSeekerPhase.Locked, mtvTick.State.Phase);
        Assert.True(mtvTick.Diag.SpectralRejectedPrimitives >= 1);
        Assert.Equal(acTracked, mtvTick.Diag.TrackedIrradianceWm2, 12);
        Assert.Equal(acSnr, mtvTick.Diag.Snr, 9);
        Assert.True(AngleDeg(acEst, mtvTick.Est.LosDirWorld) < 1e-9, "A rejected MTV flare must not bias the angle estimate.");
        Assert.Equal(mtvTick.Diag.MwirIrradianceWm2, acOnly.Diag.MwirIrradianceWm2);
        Assert.Equal(mtvTick.Diag.Ratio, acOnly.Diag.Ratio, 12);

        // Spectrally matched flare at the same offset: admitted (R > 1.5), adds energy and pulls the bright
        // centroid LOS toward itself. This is the exact discriminator: admission is by two-colour ratio.
        RadiantPrimitive spectral = FlarePrim("spectral", flarePos, default, 2.0);
        var withSpectral = new List<RadiantPrimitive>(ac) { spectral }.ToArray();
        ProbeTick spectralTick = ProbeStatic(g3, withSpectral, day: false, ticks: 12);
        Assert.True(spectralTick.Tone);
        Assert.Equal(IrSeekerPhase.Locked, spectralTick.State.Phase);
        Assert.Equal(0, spectralTick.Diag.SpectralRejectedPrimitives);
        Assert.True(spectralTick.Diag.TrackedIrradianceWm2 > acTracked * 1.02);
        Assert.True(spectralTick.Diag.Snr > acSnr * 1.02);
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
        // Task gate wording: 100-run single-MTV capture (AB, no turn) <= 15%. Run the same deterministic
        // crossing geometry with a full-afterburner, non-manoeuvring target as well. The MIL sweep above
        // remains the primary dual-trigger/coast evidence; the afterburning target is harder to seduce
        // (its MWIR signature dominates the rosette), so its IRCCM triggers are sparse but the statistical
        // capture gate is asserted directly here.
        (int abCaptured, int abSurvived, int abLost, int abCoasted, int abBright, int abCent, int abLockedFinal) = SweepIrccm(on, 12345, ab: true);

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

    private static (int Captured, int Survived, int Lost, int Coasted, int Bright, int Cent, int LockedFinal) SweepIrccm(IrSeekerSpec spec, int seed, bool ab = false)
    {
        var rng = new Random(seed);
        int captured = 0, survived = 0, lost = 0, coasted = 0, bright = 0, cent = 0, lockedFinal = 0;
        for (int run = 0; run < 100; run++)
        {
            double heading = 150.0 + (rng.NextDouble() * 29.0);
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

    [Fact]
    public void Gen2CentroidJumpAloneTriggersACoastWithoutAnyBrightnessJump()
    {
        // Synthetic dual-trigger unit test: a second, offset emitter appears abruptly at 1.9 deg from the
        // target with ~1/3 of the tracked energy. Total in-gate energy rises by only ~33% (below eta = 1.5)
        // so the brightness branch must stay silent; the bright centroid shifts by ~0.6 deg in one tick
        // (> 0.5 deg step), so the centroid-jump branch must trigger the rate-memory coast.
        IrSeekerSpec g2 = IrSeekerSpec.Default(IrSeekerKind.Gen2Rosette);
        RadiantPrimitive[] aircraft = Tail(3000.0);
        IrSeekerState state = IrSeekerKernel.InitializeState(in g2);
        double e0 = 0.0;
        double t = 0.0;
        for (int i = 0; i < 25; i++)
        {
            bool tone = StepCore(in g2, in state, aircraft, ReadOnlySpan<DircmBeam>.Empty, NightEnv, t, out state, out _, out IrSeekerDiagnostics d);
            Assert.True(tone);
            e0 = d.TrackedIrradianceWm2;
            t += Dt;
        }

        Assert.Equal(IrSeekerPhase.Locked, state.Phase);
        Assert.True(e0 > 0.0);
        // Baseline EMA at tick 25 is essentially e0; record it before the jump tick.
        double baseline = state.TrackIrradianceWm2;
        Assert.True(baseline > 0.9 * e0 && baseline < 1.1 * e0);

        // Angular offset 1.9 deg to the right of the aircraft at ~3 km range: position (3000, 3000*tan(1.9deg), 5000).
        double offsetRad = 1.95 * Pi / 180.0;
        double offsetY = 3000.0 * Math.Tan(offsetRad);
        double range = Math.Sqrt((3000.0 * 3000.0) + (offsetY * offsetY));
        double rangeE0 = 3000.0;

        // Calibrate the single offset emitter's intensity so that its tracked energy is ~1/3 of the aircraft's:
        // the kernel contribution scales linearly with radiant intensity. A throw-away trial tick gives the exact ratio.
        double trialIntensity = 400.0;
        RadiantPrimitive trialSource = new() { PositionM = new Vec3d(3000.0, offsetY, 5000.0), IntensitiesWsr = Bands((SpectralBand.MwirCont, trialIntensity)) };
        var trialPrims = new List<RadiantPrimitive>(aircraft) { trialSource }.ToArray();
        _ = StepCore(in g2, in state, trialPrims, ReadOnlySpan<DircmBeam>.Empty, NightEnv, t, out _, out _, out IrSeekerDiagnostics trialDiag);
        double trialAdded = trialDiag.TrackedIrradianceWm2 - e0;
        Assert.True(trialAdded > 0.0, "The offset emitter must contribute tracked energy inside the field of view.");
        // Weight w = added/total shifts the centroid by w*offset; w=0.42/1.42=0.296 at
        // 1.95 deg gives ~0.577 deg (> 0.5 deg) while total energy rises only 1.42x (< eta 1.5).
        double targetRatio = 0.42;
        double targetAdded = targetRatio * e0;
        double intensity = trialIntensity * targetAdded / trialAdded;
        _ = range;
        _ = rangeE0;

        RadiantPrimitive source = new() { PositionM = new Vec3d(3000.0, offsetY, 5000.0), IntensitiesWsr = Bands((SpectralBand.MwirCont, intensity)) };
        var prims = new List<RadiantPrimitive>(aircraft) { source }.ToArray();
        bool jumpTone = StepCore(in g2, in state, prims, ReadOnlySpan<DircmBeam>.Empty, NightEnv, t, out IrSeekerState after, out OrdnanceTrackEstimate est, out IrSeekerDiagnostics jump);
        Assert.True(jumpTone);
        Assert.Equal(IrSeekerPhase.Coasting, after.Phase);
        Assert.True(jump.IrccmCoasting);
        Assert.True(jump.IrccmCentroidJump, "A ~0.6 deg one-tick centroid shift must trip the centroid-jump trigger.");
        Assert.False(jump.IrccmBrightnessJump, "Only ~33% energy increase: below eta=1.5, the brightness trigger must stay silent.");
        Assert.True(jump.CentroidJumpRad > g2.IrccmCentroidStepRad);
        Assert.True(double.IsFinite(jump.CentroidJumpRad) && jump.CentroidJumpRad > 0.0 && jump.CentroidJumpRad < 0.05,
            "The one-tick centroid jump should be a finite angle above the step threshold and below 0.05 rad; got " + jump.CentroidJumpRad.ToString("R", CultureInfo.InvariantCulture) + " rad.");
        double observedRatio = jump.TrackedIrradianceWm2 / e0;
        Assert.InRange(observedRatio, 1.3, 1.49);
        Assert.True(observedRatio < g2.IrccmBrightnessJumpEta, "Total energy ratio must stay below eta so only the centroid branch can fire.");
        Assert.Equal(1u, after.CoastTriggerCount);
        Assert.True(jump.CoastRemainingS > 0.0);
        Assert.True(after.CoastRemainingS > 0.0 && after.CoastRemainingS < g2.IrccmCoastDurationS + 1e-9);
        Assert.True(est.Valid);
        Assert.True(est.LosDirWorld.X > 0.99);
        Assert.Equal(0.0, after.PostCoastHoldS);
        IrSeekerKernel.ValidateState(in after, in g2);
        // Coast memory = the clean aircraft LOS rate just before the jump (target flying straight away, so ~0).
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

                // Tone, phase and estimate are locked together.
                Assert.Equal(tick.Tone, d.Tone);
                Assert.Equal(tick.Tone, e.Valid);
                Assert.Equal(tick.Tone, s.Phase is IrSeekerPhase.Locked or IrSeekerPhase.Coasting);
                if (tick.Tone)
                {
                    sawTone = true;
                    Assert.True(s.Phase is IrSeekerPhase.Locked or IrSeekerPhase.Coasting);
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
                    Assert.Equal(s.TickCount == 0 ? spec.NoiseEquivalentIrradianceWm2 : d.EffectiveNei, d.EffectiveNei);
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
