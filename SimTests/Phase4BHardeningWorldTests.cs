using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using SimCli;
using SimCore;
using SimCore.Contracts;
using Xunit;

namespace SimTests;

/// <summary>
/// Phase 4B hardening world-layer regressions: causal per-receiver DIRCM illumination,
/// world-configured terrain for ordnance seekers and pod DIRCM, full-solar-path primitive
/// placement under an above-5-km overcast deck, and EO/IR settings in the multi-body hash.
/// </summary>
public sealed class Phase4BHardeningWorldTests
{
    private const double Dt = 1.0 / 120.0;

    [Fact]
    public void WorldTerrainOccludesOrdnanceIrSeekerAndPodDircmAndSetTerrainRefreshes()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"skydwell-harden-terrain-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            File.WriteAllBytes(Path.Combine(tempDir, "air.simdef"), ConfigBaker.Bake(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "air.yaml"))));
            File.WriteAllBytes(Path.Combine(tempDir, "airframe.simdef"), ConfigBaker.Bake(TableAirframe() + "\n" + """
                thermal_source:
                  profile: default_aircraft
                  afterburner_on: true
                """));
            File.WriteAllBytes(Path.Combine(tempDir, "pod.simdef"), ConfigBaker.Bake(PodYaml(mountToBody: "[0.0, 0.0, 1.0, 0.0]")));
            File.WriteAllBytes(Path.Combine(tempDir, "dircm.simdef"), ConfigBaker.Bake(
                "role: dircm\nkind: laser\nemission_bands: [mwir_cont]\npower_w: 1000.0\njitter_sigma_rad: 0.0\ndivergence_rad: 0.002\nmax_slew_rate_radps: 20.0"));
            File.WriteAllBytes(Path.Combine(tempDir, "missile.simdef"), ConfigBaker.Bake(BuildIrMissileYaml("gen2_rosette")));
            SimDefSet assets = SimDef.LoadDirectory(tempDir, ["air.simdef", "airframe.simdef", "pod.simdef", "dircm.simdef", "missile.simdef"]);

            SimWorld world = SimWorld.CreateMultiBody(Dt, 311UL, 8, 64, assets.ConfigSetHash);
            var targetState = new FlightState(new Vec3d(3000, 0, 5000), new Vec3d(250, 0, 0), new Quatd(0, 0, 0, 1), default);
            EntityHandle target = world.SpawnAirframe(assets, "airframe.simdef", "air.simdef", null, in targetState);
            world.SetAirframeInput(target, new PlayerInput { ThrottleLin = 0.85 });
            var podState = new OrdnanceState(new Vec3d(3000, 100, 5000), new Vec3d(0, 0, 0), new Quatd(0, 0, 0, 1), default, 0.0);
            EntityHandle pod = world.SpawnOrdnance(assets, "pod.simdef", "air.simdef", in podState);
            var cue = new DircmCue
            {
                Valid = true,
                DirectionWorld = new Vec3d(-1, 0, 0),
                RangeM = 1500.0,
                VictimPassband = SpectralBandMask.MwirCont,
                DomeCosineAlpha = 1.0,
                CueToken = 11u,
            };
            world.SetDircmCue(pod, in cue);
            var missileState = new OrdnanceState(new Vec3d(0, 0, 5000), new Vec3d(300, 0, 0), new Quatd(0, 0, 0, 1), default, 0.0);
            EntityHandle missile = world.SpawnOrdnance(assets, "missile.simdef", "air.simdef", in missileState);

            // Default planar terrain: clear ordnance seeker LOS and clear pod DIRCM link.
            SimWorld.AdvanceSteps(ref world, default, 6, Dt);
            Assert.True(world.TryGetIrSeekerState(missile, out IrSeekerState clearSeeker, out IrSeekerDiagnostics clearIrDiag));
            Assert.Equal(IrSeekerPhase.Locked, clearSeeker.Phase);
            Assert.True(clearIrDiag.Tone);
            Assert.True(world.TryGetDircmBeam(pod, out DircmBeam clearBeam));
            Assert.True(clearBeam.Valid && clearBeam.Emitting);
            Assert.True(world.TryGetDircmDiagnostics(pod, out DircmDiagnostics clearDircmDiag));
            Assert.True(clearDircmDiag.PathEvaluated);
            Assert.False(clearDircmDiag.BlockedByObstruction);

            // Install a world ridge after warm-up. SetMultiBodyTerrain must drop the cached EO/IR
            // environments so both the ordnance seeker and the DIRCM pod see it on the next tick.
            world.SetMultiBodyTerrain(new MidRidgeTerrain());
            SimWorld.AdvanceSteps(ref world, default, 1, Dt);
            Assert.True(world.TryGetIrSeekerState(missile, out IrSeekerState blockedSeeker, out IrSeekerDiagnostics blockedIrDiag));
            Assert.Equal(IrSeekerPhase.Lost, blockedSeeker.Phase);
            Assert.False(blockedIrDiag.Tone);
            Assert.Equal(0, blockedIrDiag.PrimitivesInField);
            Assert.True(world.TryGetDircmBeam(pod, out DircmBeam blockedBeam));
            Assert.False(blockedBeam.Valid);
            Assert.True(blockedBeam.Emitting);
            Assert.True(world.TryGetDircmDiagnostics(pod, out DircmDiagnostics blockedDircmDiag));
            Assert.True(blockedDircmDiag.PathEvaluated);
            Assert.True(blockedDircmDiag.BlockedByObstruction);
            Assert.Equal(OpticalObstruction.Terrain, blockedDircmDiag.Obstruction);

            // Restoring flat terrain refreshes the caches again and reacquires/reopens both links.
            var flat = new PlanarTerrainService(
                new TerrainBounds(-1e9, -1e9, 1e9, 1e9), 0.0, 0.0, 0.0, SurfaceMaterialId.SoilDryFlat, 0.0);
            world.SetMultiBodyTerrain(flat);
            SimWorld.AdvanceSteps(ref world, default, 3, Dt);
            Assert.True(world.TryGetIrSeekerState(missile, out IrSeekerState recoveredSeeker, out IrSeekerDiagnostics recoveredIrDiag));
            Assert.Equal(IrSeekerPhase.Locked, recoveredSeeker.Phase);
            Assert.True(recoveredIrDiag.Tone);
            Assert.True(world.TryGetDircmBeam(pod, out DircmBeam recoveredBeam));
            Assert.True(recoveredBeam.Valid && recoveredBeam.Emitting);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void OvercastDeckAboveFiveKilometresBlocksWorldSolarPrimitiveExclusion()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"skydwell-harden-sun-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            File.WriteAllBytes(Path.Combine(tempDir, "air.simdef"), ConfigBaker.Bake(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "air.yaml"))));
            File.WriteAllBytes(Path.Combine(tempDir, "missile.simdef"), ConfigBaker.Bake(BuildIrMissileYaml("gen2_rosette")));
            SimDefSet assets = SimDef.LoadDirectory(tempDir, ["air.simdef", "missile.simdef"]);

            SimWorld clear = SimWorld.CreateMultiBody(Dt, 312UL, 4, 32, assets.ConfigSetHash);
            var initial = new OrdnanceState(new Vec3d(0, 0, 5000), new Vec3d(300, 0, 0), new Quatd(0, 0, 0, 1), default, 0.0);
            EntityHandle clearMissile = clear.SpawnOrdnance(assets, "missile.simdef", "air.simdef", in initial);
            var sunDir = new Vec3d(1.0, 0.0, 0.08);
            sunDir = new Vec3d(sunDir.X / Math.Sqrt((sunDir.X * sunDir.X) + (sunDir.Z * sunDir.Z)), 0.0, sunDir.Z / Math.Sqrt((sunDir.X * sunDir.X) + (sunDir.Z * sunDir.Z)));
            clear.SetEoIrSunDirectionWorld(sunDir);
            SimWorld.AdvanceSteps(ref clear, default, 3, Dt);
            Assert.True(clear.TryGetIrSeekerState(clearMissile, out IrSeekerState clearState, out IrSeekerDiagnostics clearDiag));
            Assert.True(clearDiag.SunExcluded, "A clear low-elevation sun near the +X boresight must still be excluded by the full solar-path primitive.");
            Assert.Equal(IrSeekerPhase.Searching, clearState.Phase);
            Assert.False(clearDiag.Tone);
            Assert.False(clearDiag.Dazzled);

            SimWorld overcast = SimWorld.CreateMultiBody(Dt, 312UL, 4, 32, assets.ConfigSetHash);
            EntityHandle overcastMissile = overcast.SpawnOrdnance(assets, "missile.simdef", "air.simdef", in initial);
            overcast.SetEoIrSunDirectionWorld(sunDir);
            var clouds = new CloudVolumeField(2);
            // The deck is between 6 and 10 km: entirely above a 5 km fixed stand-off primitive,
            // but directly across the real solar ray from the 5 km seeker to the top of atmosphere.
            _ = clouds.Add(new Vec3d(11_000.0, -3_000.0, 6_000.0), new Vec3d(16_000.0, 3_000.0, 10_000.0), 5.0e-4);
            overcast.SetEoIrCloudField(clouds);
            SimWorld.AdvanceSteps(ref overcast, default, 3, Dt);
            Assert.True(overcast.TryGetIrSeekerState(overcastMissile, out IrSeekerState overcastState, out IrSeekerDiagnostics overcastDiag));
            Assert.False(overcastDiag.SunExcluded, "An overcast deck above 5 km must attenuate the solar primitive consistently with ComputeSunTransmittance; the 5 km stand-off must not bypass it.");
            Assert.Equal(IrSeekerPhase.Searching, overcastState.Phase);
            Assert.False(overcastDiag.Tone);
            Assert.False(overcastDiag.Dazzled);
            Assert.Equal(0.0, overcastDiag.Snr);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void SolarRayEndpointRejectsMissingAtmosphereAndMatchesTransmittanceGeometry()
    {
        var noAtmosphere = new OpticalEnvironment { Atmosphere = null! };
        ArgumentException endpointError = Assert.Throws<ArgumentException>(() =>
            OpticalPathIntegrator.ComputeSolarRayEndpoint(new Vec3d(0, 0, 5000), in noAtmosphere, out _));
        Assert.Contains("Atmosphere", endpointError.Message, StringComparison.Ordinal);
        ArgumentException transmittanceError = Assert.Throws<ArgumentException>(() =>
            OpticalPathIntegrator.ComputeSunTransmittance(SpectralBand.MwirCont, new Vec3d(0, 0, 5000), in noAtmosphere));
        Assert.Contains("Atmosphere", transmittanceError.Message, StringComparison.Ordinal);
        // The documented below-horizon zero return takes precedence for transmittance: no direct
        // solar ray exists, so a missing atmosphere is irrelevant and the result is exactly 0.
        var noAtmosphereBelowHorizon = new OpticalEnvironment { Atmosphere = null!, SunDirectionWorld = new Vec3d(1.0, 0.0, -0.1) };
        Assert.Equal(0.0, OpticalPathIntegrator.ComputeSunTransmittance(SpectralBand.MwirCont, new Vec3d(0, 0, 5000), in noAtmosphereBelowHorizon));
        // The endpoint helper validates the full environment (including a required atmosphere)
        // before any geometry, so a missing atmosphere is always rejected there.
        Assert.Throws<ArgumentException>(() =>
            OpticalPathIntegrator.ComputeSolarRayEndpoint(new Vec3d(0, 0, 5000), in noAtmosphereBelowHorizon, out _));

        string tempDir = Path.Combine(Path.GetTempPath(), $"skydwell-harden-solar-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            File.WriteAllBytes(Path.Combine(tempDir, "air.simdef"), ConfigBaker.Bake(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "air.yaml"))));
            SimDefSet assets = SimDef.LoadDirectory(tempDir, ["air.simdef"]);
            var sunDir = new Vec3d(1.0, 0.0, 0.08);
            double sunNorm = Math.Sqrt((sunDir.X * sunDir.X) + (sunDir.Z * sunDir.Z));
            sunDir = new Vec3d(sunDir.X / sunNorm, 0.0, sunDir.Z / sunNorm);
            var env = new OpticalEnvironment { Atmosphere = assets.Atmospheres["air.simdef"], SunDirectionWorld = sunDir };
            var observer = new Vec3d(1000.0, 2000.0, 5000.0);
            Vec3d endpoint = OpticalPathIntegrator.ComputeSolarRayEndpoint(observer, in env, out double pathM);
            double expectedPath = Math.Clamp((30000.0 - Math.Max(0.0, env.Atmosphere.GeometricAltitudeM(observer))) / sunDir.Z, 1000.0, 600000.0);
            Assert.InRange(Math.Abs(pathM - expectedPath), 0.0, 1e-9 * expectedPath);
            Assert.InRange(Math.Abs(endpoint.X - (observer.X + (sunDir.X * expectedPath))), 0.0, 1e-9 * expectedPath);
            Assert.InRange(Math.Abs(endpoint.Y - (observer.Y + (sunDir.Y * expectedPath))), 0.0, 1e-9);
            Assert.InRange(Math.Abs(endpoint.Z - (observer.Z + (sunDir.Z * expectedPath))), 0.0, 1e-9 * expectedPath);

            var nightEnv = new OpticalEnvironment { Atmosphere = assets.Atmospheres["air.simdef"], SunDirectionWorld = new Vec3d(1.0, 0.0, -0.1) };
            Vec3d nightEndpoint = OpticalPathIntegrator.ComputeSolarRayEndpoint(observer, in nightEnv, out double nightPathM);
            Assert.Equal(0.0, nightPathM);
            Assert.Equal(observer, nightEndpoint);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void FullPowerDircmLaserDazzlesOnlyTheSeekerItActuallyIlluminates()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"skydwell-harden-dircm-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            File.WriteAllBytes(Path.Combine(tempDir, "air.simdef"), ConfigBaker.Bake(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "air.yaml"))));
            File.WriteAllBytes(Path.Combine(tempDir, "airframe.simdef"), ConfigBaker.Bake(TableAirframe() + "\n" + """
                thermal_source:
                  profile: default_aircraft
                  afterburner_on: true
                """));
            File.WriteAllBytes(Path.Combine(tempDir, "pod.simdef"), ConfigBaker.Bake(PodYaml(mountToBody: "[0.0, 0.0, 1.0, 0.0]")));
            File.WriteAllBytes(Path.Combine(tempDir, "dircm.simdef"), ConfigBaker.Bake(
                "role: dircm\nkind: laser\nemission_bands: [mwir_cont]\npower_w: 1000.0\njitter_sigma_rad: 0.0\ndivergence_rad: 0.002\nmax_slew_rate_radps: 20.0\nmodulation_frequency_hz: 0.0"));
            File.WriteAllBytes(Path.Combine(tempDir, "missile.simdef"), ConfigBaker.Bake(BuildIrMissileYaml("gen2_rosette")));
            SimDefSet assets = SimDef.LoadDirectory(tempDir, ["air.simdef", "airframe.simdef", "pod.simdef", "dircm.simdef", "missile.simdef"]);

            SimWorld world = SimWorld.CreateMultiBody(Dt, 313UL, 12, 96, assets.ConfigSetHash);
            var targetState = new FlightState(new Vec3d(3000, 0, 5000), new Vec3d(250, 0, 0), new Quatd(0, 0, 0, 1), default);
            EntityHandle target = world.SpawnAirframe(assets, "airframe.simdef", "air.simdef", null, in targetState);
            world.SetAirframeInput(target, new PlayerInput { ThrottleLin = 0.85 });
            var podState = new OrdnanceState(new Vec3d(1500, 50, 5000), new Vec3d(0, 0, 0), new Quatd(0, 0, 0, 1), default, 0.0);
            EntityHandle pod = world.SpawnOrdnance(assets, "pod.simdef", "air.simdef", in podState);
            var aState = new OrdnanceState(new Vec3d(0, 0, 5000), new Vec3d(300, 0, 0), new Quatd(0, 0, 0, 1), default, 0.0);
            EntityHandle missileA = world.SpawnOrdnance(assets, "missile.simdef", "air.simdef", in aState);
            var bState = new OrdnanceState(new Vec3d(0, 50, 5000), new Vec3d(300, 0, 0), new Quatd(0, 0, 0, 1), default, 0.0);
            EntityHandle missileB = world.SpawnOrdnance(assets, "missile.simdef", "air.simdef", in bState);

            static void AssertSeeker(SimWorld w, EntityHandle entity, IrSeekerPhase expectedPhase, bool expectDazzled, double expectedJamSign, string label)
            {
                Assert.True(w.TryGetIrSeekerState(entity, out IrSeekerState state, out IrSeekerDiagnostics diag), label + ": state must exist");
                Assert.Equal(expectedPhase, state.Phase);
                Assert.Equal(expectDazzled, diag.Dazzled);
                if (expectDazzled)
                {
                    Assert.True(diag.JamIrradianceWm2 >= 1.0e-3, $"{label}: expected optical dazzle, jam={diag.JamIrradianceWm2:R}");
                    Assert.False(diag.Tone);
                }
                else
                {
                    Assert.Equal(0.0, diag.JamIrradianceWm2);
                    Assert.False(diag.Tone == false && expectedPhase == IrSeekerPhase.Locked, label + ": a non-dazzled unaffected seeker must keep its tone");
                    if (expectedPhase == IrSeekerPhase.Locked)
                    {
                        Assert.True(diag.Tone);
                    }
                }
            }

            static void AssertNotDazzled(SimWorld w, EntityHandle entity, string label)
            {
                Assert.True(w.TryGetIrSeekerState(entity, out _, out IrSeekerDiagnostics diag), label + ": state must exist");
                Assert.False(diag.Dazzled, label + ": must not be dazzled");
                Assert.Equal(0.0, diag.JamIrradianceWm2);
                Assert.Equal(0.0, diag.LampPullIrradianceWm2);
            }

            // Warm-up with the pod idle: both missiles see the same hot afterburning target and lock.
            SimWorld.AdvanceSteps(ref world, default, 8, Dt);
            AssertSeeker(world, missileA, IrSeekerPhase.Locked, false, 0.0, "A pre-cue");
            AssertSeeker(world, missileB, IrSeekerPhase.Locked, false, 0.0, "B pre-cue");

            // 1) Full-power 1000 W laser cued on Missile B (the closest on-axis receiver): B is dazzled, A is not.
            var cueB = new DircmCue
            {
                Valid = true,
                DirectionWorld = new Vec3d(-1, 0, 0),
                RangeM = 1500.0,
                VictimPassband = SpectralBandMask.MwirCont,
                DomeCosineAlpha = 1.0,
                CueToken = 21u,
            };
            world.SetDircmCue(pod, in cueB);
            SimWorld.AdvanceSteps(ref world, default, 2, Dt);
            Assert.True(world.TryGetDircmBeam(pod, out DircmBeam beamB));
            Assert.True(beamB.Valid && beamB.Emitting);
            Assert.True(beamB.PowerW >= 1000.0);
            AssertSeeker(world, missileB, IrSeekerPhase.Lost, true, 1.0, "B aimed-at");
            AssertSeeker(world, missileA, IrSeekerPhase.Locked, false, 0.0, "A off-axis while B is aimed");

            // 2) Re-cue the same full-power beam onto Missile A: roles swap; B is off-axis and unaffected.
            // Release first: a different nonzero token is deliberately ignored while another cue is active.
            world.ClearDircmCue(pod);
            SimWorld.AdvanceSteps(ref world, default, 1, Dt);
            world.TryGetOrdnanceState(missileA, out OrdnanceState aNow, out _);
            world.TryGetOrdnanceState(pod, out OrdnanceState podNow, out _);
            Vec3d toA = new(aNow.PositionM.X - podNow.PositionM.X, aNow.PositionM.Y - podNow.PositionM.Y, aNow.PositionM.Z - podNow.PositionM.Z);
            double rangeA = Math.Sqrt((toA.X * toA.X) + (toA.Y * toA.Y) + (toA.Z * toA.Z));
            toA = new Vec3d(toA.X / rangeA, toA.Y / rangeA, toA.Z / rangeA);
            var cueA = new DircmCue
            {
                Valid = true,
                DirectionWorld = toA,
                RangeM = rangeA,
                VictimPassband = SpectralBandMask.MwirCont,
                DomeCosineAlpha = 1.0,
                CueToken = 22u,
            };
            world.SetDircmCue(pod, in cueA);
            SimWorld.AdvanceSteps(ref world, default, 3, Dt);
            Assert.True(world.TryGetDircmBeam(pod, out DircmBeam beamA));
            Assert.True(beamA.Emitting);
            Assert.True(beamA.PowerW >= 1000.0);
            AssertSeeker(world, missileA, IrSeekerPhase.Lost, true, 1.0, "A aimed-at");
            AssertSeeker(world, missileB, IrSeekerPhase.Locked, false, 0.0, "B off-axis while A is aimed");

            // 3) Aim the emitting turret away from both missiles (15.6 deg above the -X line, within FOR):
            // the pre-baked cued-victim beam is still Valid/strong, yet neither seeker is illuminated.
            var away = new Vec3d(-1.0, 0.0, 0.28);
            double awayNorm = Math.Sqrt((away.X * away.X) + (away.Z * away.Z));
            var cueAway = new DircmCue
            {
                Valid = true,
                DirectionWorld = new Vec3d(away.X / awayNorm, 0.0, away.Z / awayNorm),
                RangeM = 1500.0,
                VictimPassband = SpectralBandMask.MwirCont,
                DomeCosineAlpha = 1.0,
                CueToken = 22u,
            };
            world.SetDircmCue(pod, in cueAway);
            SimWorld.AdvanceSteps(ref world, default, 3, Dt);
            Assert.True(world.TryGetDircmBeam(pod, out DircmBeam awayBeam));
            Assert.True(awayBeam.Emitting && awayBeam.Valid, "Away cue is within FOR on a clear path, so the cued-victim diagnostic stays valid.");
            Assert.True(awayBeam.OnDomeIrradianceWm2[(int)SpectralBand.MwirCont] > 1.0, "Away cue pre-baked irradiance must be strong to make the non-dazzle test non-vacuous.");
            // A was dazzled by the previous cue; once the beam moves off it may either still be
            // recovering (Lost/Searching) or already reacquired, but it must receive zero jam.
            AssertNotDazzled(world, missileA, "A while aimed away");
            AssertSeeker(world, missileB, IrSeekerPhase.Locked, false, 0.0, "B while aimed away");

            // 4) Occlusion: aim back at B, but place dense cloud only on the pod-to-B leg (B's line
            // to the target at y~0 stays below the cloud slab). B is not dazzled and keeps its lock.
            var clouds = new CloudVolumeField(2);
            _ = clouds.Add(new Vec3d(400.0, 45.0, 4940.0), new Vec3d(800.0, 58.0, 5060.0), 5.0e-4);
            world.SetEoIrCloudField(clouds);
            world.SetDircmCue(pod, cueB with { CueToken = 22u });
            SimWorld.AdvanceSteps(ref world, default, 3, Dt);
            Assert.True(world.TryGetDircmBeam(pod, out DircmBeam occludedBeam));
            Assert.True(occludedBeam.Emitting);
            Assert.False(occludedBeam.Valid, "The cued-victim diagnostic is cloud-blocked on the pod-to-B path.");
            Assert.True(world.TryGetDircmDiagnostics(pod, out DircmDiagnostics podDiag));
            Assert.True(podDiag.BlockedByClouds && podDiag.BlockedByAttenuation);
            AssertSeeker(world, missileB, IrSeekerPhase.Locked, false, 0.0, "B behind receiver-side cloud");
            AssertNotDazzled(world, missileA, "A while beam is cloud-blocked on B path");
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void MultiBodyHashCoversSunDirectionAndCloudFieldDigest()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"skydwell-harden-hash-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            File.WriteAllBytes(Path.Combine(tempDir, "air.simdef"), ConfigBaker.Bake(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "air.yaml"))));
            File.WriteAllBytes(Path.Combine(tempDir, "missile.simdef"), ConfigBaker.Bake(BuildIrMissileYaml("gen2_rosette")));
            SimDefSet assets = SimDef.LoadDirectory(tempDir, ["air.simdef", "missile.simdef"]);
            static SimWorld Create(SimDefSet a, out EntityHandle missile)
            {
                SimWorld w = SimWorld.CreateMultiBody(Dt, 314UL, 4, 32, a.ConfigSetHash);
                var initial = new OrdnanceState(new Vec3d(0, 0, 5000), new Vec3d(300, 0, 0), new Quatd(0, 0, 0, 1), default, 0.0);
                missile = w.SpawnOrdnance(a, "missile.simdef", "air.simdef", in initial);
                SimWorld.AdvanceSteps(ref w, default, 2, Dt);
                return w;
            }

            static string HashHex(in SimWorld w)
            {
                byte[] hash = new byte[32];
                SimWorld.ComputeStateHash(in w, hash);
                return Convert.ToHexString(hash);
            }

            SimWorld baseline = Create(assets, out _);
            string baselineHash = HashHex(in baseline);
            SimWorld same = Create(assets, out _);
            Assert.Equal(baselineHash, HashHex(in same));

            SimWorld sunA = Create(assets, out _);
            sunA.SetEoIrSunDirectionWorld(new Vec3d(0.6, 0.3, 0.74));
            SimWorld sunB = Create(assets, out _);
            sunB.SetEoIrSunDirectionWorld(new Vec3d(0.6, 0.3, 0.74));
            SimWorld sunOther = Create(assets, out _);
            sunOther.SetEoIrSunDirectionWorld(new Vec3d(-0.2, 0.9, 0.38));
            Assert.Equal(HashHex(in sunA), HashHex(in sunB));
            Assert.NotEqual(HashHex(in sunA), HashHex(in sunOther));
            Assert.NotEqual(HashHex(in sunA), baselineHash);

            SimWorld cloudA = Create(assets, out _);
            var cloudsA = new CloudVolumeField(2);
            _ = cloudsA.Add(new Vec3d(500, -500, 4000), new Vec3d(800, 500, 5000), 5e-4);
            cloudA.SetEoIrCloudField(cloudsA);
            SimWorld cloudACopy = Create(assets, out _);
            var cloudsACopy = new CloudVolumeField(2);
            _ = cloudsACopy.Add(new Vec3d(500, -500, 4000), new Vec3d(800, 500, 5000), 5e-4);
            cloudACopy.SetEoIrCloudField(cloudsACopy);
            SimWorld cloudOther = Create(assets, out _);
            var cloudsOther = new CloudVolumeField(2);
            _ = cloudsOther.Add(new Vec3d(500, -500, 4000), new Vec3d(800, 500, 5000), 1e-3);
            cloudOther.SetEoIrCloudField(cloudsOther);
            Assert.Equal(HashHex(in cloudA), HashHex(in cloudACopy));
            Assert.NotEqual(HashHex(in cloudA), HashHex(in cloudOther));
            Assert.NotEqual(HashHex(in cloudA), baselineHash);

            SimWorld clone = Create(assets, out _);
            SimWorld.CloneForScratch(in cloudA, ref clone);
            Assert.Equal(HashHex(in cloudA), HashHex(in clone));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void IrSeekerIfovSection26RoundTripsAndLegacySection24UsesGenerationDefault()
    {
        string baselineYaml = BuildIrMissileYaml("gen2_rosette");
        byte[] legacyPack = ConfigBaker.Bake(baselineYaml);
        Assert.Equal(-1, FindSectionPayloadOffset(legacyPack, 26));
        SimDefSet legacy = SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>> { ["legacy.simdef"] = legacyPack });
        IrSeekerSpec legacySpec = legacy.Ordnances["legacy.simdef"].IrSeeker!;
        Assert.Equal(0.007, legacySpec.IfovRad);
        Assert.Equal(0.035, legacySpec.ScanFovRad);
        Assert.Equal(5.5, legacySpec.AcquisitionSnrThreshold);
        Assert.Equal(2.75, legacySpec.TrackDropSnrThreshold);

        string customYaml = baselineYaml.Replace("  kind: gen2_rosette", "  kind: gen2_rosette\n  ifov_rad: 0.0065\n  scan_fov_rad: 0.035\n  track_drop_snr_threshold: 2.8");
        byte[] customPack = ConfigBaker.Bake(customYaml);
        Assert.Equal(customPack, ConfigBaker.Bake(customYaml));
        Assert.Equal(268, (int)BinaryPrimitives.ReadUInt32LittleEndian(customPack.AsSpan(FindSectionPayloadOffset(customPack, 24) - 4, 4)));
        int ifovOffset = FindSectionPayloadOffset(customPack, 26);
        Assert.True(ifovOffset > 0);
        Assert.Equal((ushort)0, BinaryPrimitives.ReadUInt16LittleEndian(customPack.AsSpan(ifovOffset - SimDef.SectionHeaderSize + 2, 2)));
        Assert.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(customPack.AsSpan(ifovOffset - SimDef.SectionHeaderSize + 4, 2)));
        Assert.Equal(8u, BinaryPrimitives.ReadUInt32LittleEndian(customPack.AsSpan(ifovOffset - 4, 4)));
        Assert.Equal(0.0065, BitConverter.ToDouble(customPack.AsSpan(ifovOffset, 8)));
        SimDefSet custom = SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>> { ["custom.simdef"] = customPack });
        IrSeekerSpec customSpec = custom.Ordnances["custom.simdef"].IrSeeker!;
        Assert.Equal(0.0065, customSpec.IfovRad);
        Assert.Equal(0.035, customSpec.ScanFovRad);
        Assert.Equal(2.8, customSpec.TrackDropSnrThreshold);

        // An explicit IFOV above the scan/tracking FOV or outside (0, 0.5] is rejected at bake/load.
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(baselineYaml.Replace("  kind: gen2_rosette", "  kind: gen2_rosette\n  ifov_rad: 0.04")));
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(baselineYaml.Replace("  kind: gen2_rosette", "  kind: gen2_rosette\n  ifov_rad: 0.0")));
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(baselineYaml.Replace("  kind: gen2_rosette", "  kind: gen2_rosette\n  field_of_view_rad: 0.03\n  scan_fov_rad: 0.03")));
    }

    // ------------------------------------------------------------------ fixtures

    private static string PodYaml(string mountToBody) => $$"""
        role: ordnance
        launch_mass_kg: 10.0
        inertia_kgm2: [0.05, 1.0]
        reference:
          area_m2: 0.01
          length_m: 0.5
        aero:
          cx_k_lin: 1.0
          dist_from_cm_to_stab_m: 0.1
          wdk_lin: [0.05, 0.1, 0.1]
          drag_curve:
            - [0.0, 0.3]
            - [1.0, 0.4]
            - [3.0, 0.5]
        sensor_mounts:
          - kind: dircm
            asset: dircm.simdef
            offset_body_m: [0.0, 0.0, 0.0]
            mount_to_body: {{mountToBody}}
        """;

    private static int FindSectionPayloadOffset(byte[] pack, ushort sectionId)
    {
        int offset = SimDef.HeaderSize;
        ushort count = BinaryPrimitives.ReadUInt16LittleEndian(pack.AsSpan(14, 2));
        for (int i = 0; i < count; i++)
        {
            ushort id = BinaryPrimitives.ReadUInt16LittleEndian(pack.AsSpan(offset, 2));
            uint length = BinaryPrimitives.ReadUInt32LittleEndian(pack.AsSpan(offset + 8, 4));
            if (id == sectionId)
            {
                return offset + SimDef.SectionHeaderSize;
            }

            offset += SimDef.SectionHeaderSize + checked((int)length);
        }

        return -1;
    }

    private static string BuildIrMissileYaml(string kind) => $"""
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
          kind: {kind}
        """;

    private static string TableAirframe() => """
        role: airframe
        meta: { schema_version: 1, status: draft, sources: [], estimates: ["Synthetic table airframe for EOIR hardening tests."] }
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
        rcs:
          nose_m2: 1.5
          beam_m2: 12.0
          tail_m2: 4.0
        """;

    /// <summary>Vertical optical ridge slab at x in [2000, 2100] m below 6 km geometric altitude.</summary>
    private sealed class MidRidgeTerrain : ITerrainService, IDeterministicTerrainDigest
    {
        public ulong ComputeStateDigest() => 0x52494447455F3032UL;

        public TerrainRayHit RaycastLos(Vec3d originM, Vec3d targetM) => RaycastLos(originM, targetM, HorizonModel.OpticalGeometric);

        public TerrainRayHit RaycastLos(Vec3d originM, Vec3d targetM, HorizonModel horizon)
        {
            if (horizon != HorizonModel.OpticalGeometric || originM.X == targetM.X)
            {
                return default;
            }

            if ((originM.X - 2050.0) * (targetM.X - 2050.0) > 0.0)
            {
                return default;
            }

            double s = (2050.0 - originM.X) / (targetM.X - originM.X);
            if (!(s > 0.0 && s < 1.0))
            {
                return default;
            }

            double z = originM.Z + (s * (targetM.Z - originM.Z));
            if (!(z > 0.0 && z < 6000.0))
            {
                return default;
            }

            return new TerrainRayHit
            {
                Occluded = true,
                HitPosM = new Vec3d(2050.0, originM.Y + (s * (targetM.Y - originM.Y)), z),
                HitNormal = new Vec3d(-1.0, 0.0, 0.0),
                HitDistanceM = s,
                MaterialId = SurfaceMaterialId.SoilDryFlat,
            };
        }

        public SurfaceSample SampleSurface(double xM, double yM) => new()
        {
            HeightM = xM >= 2000.0 && xM <= 2100.0 ? 6000.0 : 0.0,
            Normal = new Vec3d(0.0, 0.0, 1.0),
            MaterialId = SurfaceMaterialId.SoilDryFlat,
            LocalRoughnessSigmaHM = 0.0,
        };
    }
}
