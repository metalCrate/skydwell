using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using SimCli;
using SimCore;
using SimCore.Contracts;
using Xunit;

namespace SimTests;

/// <summary>
/// Lead-owned, blind-interface kernel checks that complement the DirCM lamp/laser tests and
/// the world-level acquisition tests: Gen 3 two-colour admission/rejection and the Gen 2
/// IRCCM coast trigger compared with an IRCCM-disabled counterfactual.
/// </summary>
public sealed class Phase4BIrKernelTests
{
    private const double Dt = 1.0 / 120.0;
    private const double RangeM = 1500.0;

    [Fact]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Task-required test name in the Phase 4B acceptance matrix.")]
    public void Radiometry_NoEntityIdentityLeak_Test()
    {
        // The kernel receives only physical radiometry: the same emitted primitive is
        // evaluated twice under conceptually different producers (an aircraft and a flare)
        // by two independent callers. Because no label crosses the interface, the complete
        // state, track estimate, diagnostics and state hash must be bit-identical.
        OpticalEnvironment environment = LoadNightEnvironment();
        var sensorPos = new Vec3d(0, 0, 5000);
        foreach (IrSeekerKind kind in new[] { IrSeekerKind.Gen1Reticle, IrSeekerKind.Gen2Rosette, IrSeekerKind.Gen3TwoColor })
        {
            IrSeekerSpec spec = IrSeekerSpec.Default(kind);
            var values = default(SpectralBandValues);
            values[(int)SpectralBand.MwirCont] = 500.0;
            values[(int)SpectralBand.MwirPlume] = 120.0;
            values[(int)SpectralBand.Swir] = 260.0;
            RadiantPrimitive emittedByAircraft = new()
            {
                PositionM = new Vec3d(RangeM, 0, 5000),
                VelocityMps = new Vec3d(0, -30.0, 0),
                ProjectedAreaM2 = 0.05,
                IntensitiesWsr = values,
            };
            IrRun aircraft = Run(spec, environment, sensorPos, [emittedByAircraft]);
            IrRun flare = Run(spec, environment, sensorPos, [emittedByAircraft]);

            static byte[] StateBytes(IrRun run)
            {
                using var stream = new MemoryStream();
                using var writer = new BinaryWriter(stream);
                IrSeekerState state = run.State;
                IrSeekerKernel.WriteStateHash(in state, writer);
                writer.Flush();
                return stream.ToArray();
            }

            Assert.Equal(StateBytes(aircraft), StateBytes(flare));
            Assert.Equal(aircraft.Estimate, flare.Estimate);
            Assert.Equal(aircraft.Tone, flare.Tone);
            Assert.Equal(aircraft.Diagnostics, flare.Diagnostics);
            Assert.Equal(aircraft.State, flare.State);
            Assert.True(aircraft.Tone, $"{kind} should track the shared physical emitter.");
            Assert.True(aircraft.MaxSnr > 0.0);
        }

        // Structural guard: the kernel's public surface names no entity/flare/faction or
        // afterburner label; only physical/state types are accepted.
        string[] forbidden = ["Entity", "Flare", "Faction", "Afterburner", "IsDecoy", "Threat"];
        foreach (MethodInfo method in typeof(IrSeekerKernel).GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly))
        {
            Assert.DoesNotContain(forbidden, word =>
                method.Name.Contains(word, StringComparison.Ordinal) ||
                method.GetParameters().Any(p => p.ParameterType.Name.Contains(word, StringComparison.Ordinal)));
        }

        foreach (PropertyInfo property in typeof(IrSeekerKernel).GetProperties(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly))
        {
            Assert.DoesNotContain(forbidden, word => property.Name.Contains(word, StringComparison.Ordinal));
        }
    }

    [Fact]
    public void Gen3TwoColorAdmitsHighMwirToSwirRatioAndRejectsPlumeLikeRatio()
    {
        OpticalEnvironment environment = LoadNightEnvironment();
        IrSeekerSpec spec = IrSeekerSpec.Default(IrSeekerKind.Gen3TwoColor);
        var sensorPos = new Vec3d(0, 0, 5000);

        // Hot body: MWIR_Cont 400 W/sr, SWIR 100 W/sr -> ratio well above 1.5.
        RadiantPrimitive hotBody = TargetMwirSwir(mwirContWsr: 400.0, swirWsr: 100.0);
        IrRun admitted = Run(spec, environment, sensorPos, [hotBody]);
        Assert.True(admitted.Tone, $"High-ratio body should be admitted: ratio={admitted.Diagnostics.Ratio}, mwir={admitted.Diagnostics.MwirIrradianceWm2}, swir={admitted.Diagnostics.SwirIrradianceWm2}.");
        Assert.True(admitted.State.Phase is IrSeekerPhase.Locked or IrSeekerPhase.Coasting);
        Assert.True(admitted.Diagnostics.Ratio > spec.TwoColorRatioThreshold);
        Assert.Equal(0, admitted.Diagnostics.SpectralRejectedPrimitives);

        // Afterburner-like plume: MWIR_Cont 400, SWIR 800 -> ratio ~0.5, below the ratio gate.
        RadiantPrimitive plumeLike = TargetMwirSwir(mwirContWsr: 400.0, swirWsr: 800.0);
        IrRun rejected = Run(spec, environment, sensorPos, [plumeLike]);
        Assert.False(rejected.Tone, $"Low-ratio plume should be rejected: ratio={rejected.Diagnostics.Ratio}, mwir={rejected.Diagnostics.MwirIrradianceWm2}, swir={rejected.Diagnostics.SwirIrradianceWm2}.");
        Assert.True(rejected.State.Phase is IrSeekerPhase.Searching or IrSeekerPhase.Lost);
        Assert.True(rejected.Diagnostics.Ratio < spec.TwoColorRatioThreshold);
        Assert.True(rejected.Diagnostics.SpectralRejectedPrimitives > 0);
        Assert.Equal(default, rejected.Estimate);

        // Spectral flare countermeasure: MWIR_Cont 60, MWIR_Plume 300 (sum 360), SWIR 1000
        // -> combined ratio still below threshold despite a large raw MWIR intensity.
        var flareValues = default(SpectralBandValues);
        flareValues[(int)SpectralBand.MwirCont] = 60.0;
        flareValues[(int)SpectralBand.MwirPlume] = 300.0;
        flareValues[(int)SpectralBand.Swir] = 1000.0;
        RadiantPrimitive flare = new()
        {
            PositionM = new Vec3d(RangeM, 0, 5000),
            ProjectedAreaM2 = 0.02,
            IntensitiesWsr = flareValues,
        };
        IrRun flareRun = Run(spec, environment, sensorPos, [hotBody, flare]);
        // A strong admitted body plus a rejected flare may still track the body, but the
        // flare must never be admitted as the sole tracked source.
        IrRun flareOnly = Run(spec, environment, sensorPos, [flare]);
        Assert.False(flareOnly.Tone, $"Spectral flare should be rejected: ratio={flareOnly.Diagnostics.Ratio}.");
        Assert.True(flareOnly.Diagnostics.SpectralRejectedPrimitives > 0);
    }

    [Fact]
    public void Gen2BrightnessJumpTriggersCoastWhileIrccmDisabledStaysLockedOnFlare()
    {
        OpticalEnvironment environment = LoadNightEnvironment();
        IrSeekerSpec irccmOn = IrSeekerSpec.Default(IrSeekerKind.Gen2Rosette);
        IrSeekerSpec irccmOff = irccmOn with
        {
            IrccmBrightnessJumpEta = 1.0e9,
            IrccmCentroidStepRad = 0.5,
        };
        var sensorPos = new Vec3d(0, 0, 5000);
        const int FlareTick = 30;

        // A crossing target develops a clean LOS rate before a bright MTV-like flare
        // ignites 25 m off-axis at tick 30 (about 0.95 deg at 1500 m).
        IrRun RunScenario(IrSeekerSpec spec) => Run(
            spec,
            environment,
            sensorPos,
            [],
            (tick, lightOut) =>
            {
                double t = tick * Dt;
                Vec3d targetPos = new(RangeM, -40.0 * t, 5000.0);
                var values = default(SpectralBandValues);
                values[(int)SpectralBand.MwirCont] = 500.0;
                values[(int)SpectralBand.MwirPlume] = 250.0;
                values[(int)SpectralBand.Swir] = 120.0;
                lightOut.Add(new RadiantPrimitive
                {
                    PositionM = targetPos,
                    VelocityMps = new Vec3d(0, -40.0, 0),
                    ProjectedAreaM2 = 0.05,
                    IntensitiesWsr = values,
                });
                if (tick >= FlareTick)
                {
                    var flareValues = default(SpectralBandValues);
                    flareValues[(int)SpectralBand.MwirCont] = 900.0;
                    flareValues[(int)SpectralBand.MwirPlume] = 3000.0;
                    flareValues[(int)SpectralBand.Swir] = 500.0;
                    lightOut.Add(new RadiantPrimitive
                    {
                        PositionM = new Vec3d(targetPos.X, targetPos.Y + 25.0, targetPos.Z),
                        VelocityMps = new Vec3d(0, -140.0, 0),
                        ProjectedAreaM2 = 0.08,
                        IntensitiesWsr = flareValues,
                    });
                }
            },
            ticks: 55);

        IrRun on = RunScenario(irccmOn);
        IrRun off = RunScenario(irccmOff);
        Assert.True(on.Tone);
        Assert.True(off.Tone);
        Assert.True(on.Diagnostics.CoastTriggerCount > 0,
            $"Expected a brightness/centroid jump coast after flare ignition; triggers={on.Diagnostics.CoastTriggerCount}, max snr={on.MaxSnr}, max ratio={on.MaxBurnRatio}.");
        Assert.True(on.Diagnostics.IrccmCoasting || on.State.CoastTriggerCount > 0);
        // The coasting filter rejects the flare; the disabled counterfactual tracks the
        // blended (aircraft+flare) centroid and therefore diverges in LOS direction.
        Vec3d onLos = on.State.LosDirWorld;
        Vec3d offLos = off.State.LosDirWorld;
        double angularSeparation = Math.Acos(Math.Clamp(
            (onLos.X * offLos.X) + (onLos.Y * offLos.Y) + (onLos.Z * offLos.Z), -1.0, 1.0));
        Assert.True(angularSeparation > 1.0e-4,
            $"IRCCM-on and IRCCM-off should end at different LOS directions; separation={angularSeparation} rad, onLos={onLos}, offLos={offLos}.");
        Assert.True(on.State.CoastTriggerCount >= 1);
        Assert.True(on.TrackSnrs.Count > 0 && off.TrackSnrs.Count > 0);
    }

    [Fact]
    public void IrSunExclusionEnvironmentBranchIsAttenuatedByDenseCloudOnSolarRay()
    {
        IrSeekerSpec spec = IrSeekerSpec.Default(IrSeekerKind.Gen2Rosette);
        OpticalEnvironment night = LoadNightEnvironment();
        var sensorPos = new Vec3d(0.0, 0.0, 5000.0);
        Vec3d sunDir = NormalizeVec(new Vec3d(1.0, 0.17, 0.08));
        RadiantPrimitive target = TargetMwirSwir(mwirContWsr: 400.0, swirWsr: 100.0);

        var clear = new OpticalEnvironment
        {
            Atmosphere = night.Atmosphere,
            SunDirectionWorld = sunDir,
        };
        var clouds = new CloudVolumeField(4);
        _ = clouds.Add(new Vec3d(2900.0, 400.0, 5150.0), new Vec3d(3100.0, 650.0, 5350.0), 5.0e-4);
        var cloudy = new OpticalEnvironment
        {
            Atmosphere = night.Atmosphere,
            SunDirectionWorld = sunDir,
            Clouds = clouds,
        };

        double clearTau = OpticalPathIntegrator.ComputeSunTransmittance(SpectralBand.MwirCont, sensorPos, in clear);
        double cloudyTau = OpticalPathIntegrator.ComputeSunTransmittance(SpectralBand.MwirCont, sensorPos, in cloudy);
        Assert.True(clearTau > 0.0);
        Assert.True(cloudyTau < clearTau * 1.0e-3, $"Dense cloud on the solar ray must extinguish solar transmittance; clear={clearTau}, cloudy={cloudyTau}.");
        Assert.True((60.0 + 5.0) * cloudyTau < spec.SunDazzleThresholdWm2);

        // Clear day, sun 9.6 degrees off boresight (inside the 15-degree cone): the
        // environment solar irradiance breaks/refuses acquisition.
        IrRun clearRun = Run(spec, clear, sensorPos, [target], ticks: 12);
        Assert.False(clearRun.Tone);
        Assert.True(clearRun.Diagnostics.SunExcluded);
        Assert.Equal(IrSeekerPhase.Searching, clearRun.State.Phase);

        // The same sun behind dense cloud on the sensor-to-sun ray no longer excludes, and
        // the target at +X (whose own path avoids the cloud slab) is tracked normally.
        IrRun cloudyRun = Run(spec, cloudy, sensorPos, [target], ticks: 12);
        Assert.False(cloudyRun.Diagnostics.SunExcluded);
        Assert.True(cloudyRun.Tone, $"Target should be tracked once the sun is cloud-blocked; phase={cloudyRun.State.Phase}, snr={cloudyRun.Diagnostics.Snr}.");
        Assert.Equal(IrSeekerPhase.Locked, cloudyRun.State.Phase);
    }

    [Fact]
    public void IrSunExclusionSeesUnoccludedSolarPrimitiveOutsideTrackingGateButNotThroughCloud()
    {
        IrSeekerSpec spec = IrSeekerSpec.Default(IrSeekerKind.Gen2Rosette);
        OpticalEnvironment night = LoadNightEnvironment();
        var sensorPos = new Vec3d(0.0, 0.0, 5000.0);
        Vec3d sunDir = NormalizeVec(new Vec3d(1.0, 0.17, 0.08));
        RadiantPrimitive target = TargetMwirSwir(mwirContWsr: 400.0, swirWsr: 100.0);

        // Environment sun irradiances are zeroed so only the physical solar primitive can
        // trigger exclusion. It sits 9.6 degrees off boresight: outside the ~2-degree
        // tracking gate, but inside the 15-degree solar exclusion cone.
        const double distanceM = 5000.0;
        double scale = distanceM * distanceM;
        var sunValues = default(SpectralBandValues);
        sunValues[(int)SpectralBand.NearUv] = 120.0 * scale;
        sunValues[(int)SpectralBand.Swir] = 250.0 * scale;
        sunValues[(int)SpectralBand.MwirCont] = 60.0 * scale;
        sunValues[(int)SpectralBand.MwirPlume] = 5.0 * scale;
        var solarPrimitive = new RadiantPrimitive
        {
            PositionM = new Vec3d(
                sensorPos.X + (sunDir.X * distanceM),
                sensorPos.Y + (sunDir.Y * distanceM),
                sensorPos.Z + (sunDir.Z * distanceM)),
            ProjectedAreaM2 = Math.PI * Math.Pow(distanceM * 0.00465, 2.0),
            RadiusM = distanceM * 0.00465,
            IsOpaqueSolid = true,
            IntensitiesWsr = sunValues,
        };

        var zeroSunClear = new OpticalEnvironment
        {
            Atmosphere = night.Atmosphere,
            SunDirectionWorld = sunDir,
            SunUvcIrradianceWm2 = 0.0,
            SunNearUvIrradianceWm2 = 0.0,
            SunSwirIrradianceWm2 = 0.0,
            SunMwirContIrradianceWm2 = 0.0,
            SunMwirPlumeIrradianceWm2 = 0.0,
            SunLwirIrradianceWm2 = 0.0,
        };
        var clouds = new CloudVolumeField(4);
        _ = clouds.Add(new Vec3d(2900.0, 400.0, 5150.0), new Vec3d(3100.0, 650.0, 5350.0), 5.0e-4);
        var zeroSunCloudy = new OpticalEnvironment
        {
            Atmosphere = night.Atmosphere,
            SunDirectionWorld = sunDir,
            Clouds = clouds,
            SunUvcIrradianceWm2 = 0.0,
            SunNearUvIrradianceWm2 = 0.0,
            SunSwirIrradianceWm2 = 0.0,
            SunMwirContIrradianceWm2 = 0.0,
            SunMwirPlumeIrradianceWm2 = 0.0,
            SunLwirIrradianceWm2 = 0.0,
        };

        IrRun clearRun = Run(spec, zeroSunClear, sensorPos, [target, solarPrimitive], ticks: 12);
        Assert.False(clearRun.Tone);
        Assert.True(clearRun.Diagnostics.SunExcluded);
        Assert.Equal(IrSeekerPhase.Searching, clearRun.State.Phase);

        IrRun cloudyRun = Run(spec, zeroSunCloudy, sensorPos, [target, solarPrimitive], ticks: 12);
        Assert.False(cloudyRun.Diagnostics.SunExcluded);
        Assert.True(cloudyRun.Tone, $"Target should be tracked once the solar primitive is cloud-blocked; phase={cloudyRun.State.Phase}, snr={cloudyRun.Diagnostics.Snr}.");
        Assert.Equal(IrSeekerPhase.Locked, cloudyRun.State.Phase);
    }

    private static Vec3d NormalizeVec(Vec3d v)
    {
        double n = Math.Sqrt((v.X * v.X) + (v.Y * v.Y) + (v.Z * v.Z));
        return new Vec3d(v.X / n, v.Y / n, v.Z / n);
    }

    private static RadiantPrimitive TargetMwirSwir(double mwirContWsr, double swirWsr)
    {
        var values = default(SpectralBandValues);
        values[(int)SpectralBand.MwirCont] = mwirContWsr;
        values[(int)SpectralBand.Swir] = swirWsr;
        return new RadiantPrimitive
        {
            PositionM = new Vec3d(RangeM, 0, 5000),
            ProjectedAreaM2 = 0.05,
            IntensitiesWsr = values,
        };
    }

    private static OpticalEnvironment LoadNightEnvironment()
    {
        string airYaml = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "air.yaml"));
        SimDefSet assets = SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>>
        {
            ["air.simdef"] = ConfigBaker.Bake(airYaml),
        });
        return new OpticalEnvironment
        {
            Atmosphere = assets.Atmospheres["air.simdef"],
            SunDirectionWorld = new Vec3d(0, 0, -1),
        };
    }

    private sealed class IrRun
    {
        public IrSeekerState State { get; set; }
        public OrdnanceTrackEstimate Estimate { get; set; }
        public IrSeekerDiagnostics Diagnostics { get; set; }
        public bool Tone { get; set; }
        public double MaxSnr { get; set; }
        public double MaxBurnRatio { get; set; }
        public List<double> TrackSnrs { get; } = [];
    }

    private static IrRun Run(
        IrSeekerSpec spec,
        OpticalEnvironment environment,
        Vec3d sensorPos,
        RadiantPrimitive[] staticPrimitives,
        Action<int, List<RadiantPrimitive>>? onTick = null,
        int ticks = 24)
    {
        IrSeekerState state = IrSeekerKernel.InitializeState(in spec);
        var run = new IrRun();
        var primitives = new List<RadiantPrimitive>(4);
        ReadOnlySpan<DircmBeam> noBeams = ReadOnlySpan<DircmBeam>.Empty;
        for (int tick = 0; tick < ticks; tick++)
        {
            primitives.Clear();
            primitives.AddRange(staticPrimitives);
            onTick?.Invoke(tick, primitives);
            double t = tick * Dt;
            bool tone = IrSeekerKernel.Evaluate(
                in spec,
                in state,
                primitives.ToArray(),
                noBeams,
                in environment,
                sensorPos,
                default,
                new Quatd(0, 0, 0, 1),
                t,
                Dt,
                out IrSeekerState next,
                out OrdnanceTrackEstimate estimate,
                out IrSeekerDiagnostics diagnostics);
            state = next;
            run.State = state;
            run.Estimate = estimate;
            run.Diagnostics = diagnostics;
            run.Tone = tone;
            run.MaxSnr = Math.Max(run.MaxSnr, diagnostics.Snr);
            if (tone)
            {
                run.TrackSnrs.Add(diagnostics.Snr);
            }
        }

        return run;
    }
}
