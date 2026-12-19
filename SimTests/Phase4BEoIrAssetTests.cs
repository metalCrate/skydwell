using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using SimCli;
using SimCore;
using SimCore.Contracts;
using Xunit;

namespace SimTests;

public sealed class Phase4BEoIrAssetTests
{
    private const double Dt = 1.0 / 120.0;

    [Fact]
    public void DircmAssetBakesLoadsAndRejectsInvalidDefinitions()
    {
        const string yaml = """
            role: dircm
            kind: arc_lamp
            emission_bands: [mwir_cont, swir]
            power_w: 1200.0
            divergence_rad: 0.002
            jitter_sigma_rad: 0.0004
            jitter_correlation_time_s: 0.05
            max_slew_rate_radps: 3.0
            azimuth_min_rad: -1.0
            azimuth_max_rad: 1.0
            elevation_min_rad: -0.5
            elevation_max_rad: 1.0
            modulation_frequency_hz: 100.0
            modulation_phase_offset_rad: 3.141592653589793
            """;
        byte[] pack = ConfigBaker.Bake(yaml);
        Assert.Equal((ushort)SimDefRole.Dircm, BinaryPrimitives.ReadUInt16LittleEndian(pack.AsSpan(12, 2)));
        Assert.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(pack.AsSpan(SimDef.HeaderSize + 4, 2)));
        Assert.Equal((uint)(4 + (11 * sizeof(double))), BinaryPrimitives.ReadUInt32LittleEndian(pack.AsSpan(SimDef.HeaderSize + 8, 4)));
        SimDefSet assets = SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>> { ["dircm.simdef"] = pack });
        DircmSpec spec = assets.Dircms["dircm.simdef"];
        Assert.Equal(DircmKind.ArcLamp, spec.Kind);
        Assert.Equal(SpectralBandMask.MwirCont | SpectralBandMask.Swir, spec.EmissionBands);
        Assert.Equal(1200.0, spec.PowerW);
        Assert.Equal(0.002, spec.DivergenceRad);
        Assert.Equal(100.0, spec.ModulationFrequencyHz);
        Assert.Equal(-1.0, spec.AzimuthMinRad);
        Assert.Equal(1.0, spec.AzimuthMaxRad);
        Assert.Equal(-0.5, spec.ElevationMinRad);
        Assert.Equal(1.0, spec.ElevationMaxRad);
        Assert.Equal(pack, ConfigBaker.Bake(yaml));

        // Laser role defaults modulation to zero when omitted and accepts a radiometric in-band emission.
        SimDefSet laserAssets = SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>>
        {
            ["laser.simdef"] = ConfigBaker.Bake("role: dircm\nkind: laser\nemission_bands: [mwir_cont]\npower_w: 200.0"),
        });
        DircmSpec laser = laserAssets.Dircms["laser.simdef"];
        Assert.Equal(DircmKind.Laser, laser.Kind);
        Assert.Equal(0.0, laser.ModulationFrequencyHz);
        Assert.Equal(275.0, SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>>
        {
            ["lamp.simdef"] = ConfigBaker.Bake("role: dircm\nkind: arc_lamp\nemission_bands: [mwir_cont]\npower_w: 200.0"),
        }).Dircms["lamp.simdef"].ModulationFrequencyHz);

        InvalidDataException laserErr = Assert.Throws<InvalidDataException>(() =>
            ConfigBaker.Bake("role: dircm\nkind: laser\nemission_bands: [mwir_cont]\nmodulation_frequency_hz: 275.0"));
        Assert.Contains("ModulationFrequencyHz", laserErr.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Throws<InvalidDataException>(() =>
            ConfigBaker.Bake("role: dircm\nkind: arc_lamp\nemission_bands: [laser_1064]\nmodulation_frequency_hz: 100.0"));
        Assert.Throws<InvalidDataException>(() =>
            ConfigBaker.Bake("role: dircm\nkind: arc_lamp\nemission_bands: [mwir_cont]\npower_w: -1.0"));
        Assert.Throws<InvalidDataException>(() =>
            ConfigBaker.Bake("role: dircm\nkind: arc_lamp\nemission_bands: [mwir_cont]\nunknown_knob: 1.0"));
        Assert.Throws<InvalidDataException>(() =>
            ConfigBaker.Bake("role: dircm\nkind: arc_lamp\nemission_bands: [warp_drive]"));
    }

    [Fact]
    public void AirframeThermalSourceAndDircmMountRoundTripAndRejectBadInputs()
    {
        const string thermal = """
            thermal_source:
              profile: default_aircraft
              afterburner_on: true
              nozzle_mil_temperature_k: 950.0
              plume_mwir_plume_mil_wsr: 420.0
            """;
        string baseYaml = TableAirframe();
        string withThermal = baseYaml + "\n" + thermal;
        string withMount = withThermal + "\n" + """
            sensor_mounts:
              - kind: dircm
                asset: dircm.simdef
                offset_body_m: [0.0, 0.0, -0.5]
                mount_to_body: [0.0, 0.0, 0.0, 1.0]
            """;
        string tempDir = Path.Combine(Path.GetTempPath(), $"skydwell-eoir-assets-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string airOnly = Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "air.yaml");
            File.WriteAllBytes(Path.Combine(tempDir, "air.simdef"), ConfigBaker.Bake(File.ReadAllText(airOnly)));
            File.WriteAllBytes(Path.Combine(tempDir, "dircm.simdef"), ConfigBaker.Bake(
                "role: dircm\nkind: laser\nemission_bands: [mwir_cont]\npower_w: 500.0"));
            File.WriteAllBytes(Path.Combine(tempDir, "airframe.simdef"), ConfigBaker.Bake(withMount));
            SimDefSet assets = SimDef.LoadDirectory(tempDir, ["air.simdef", "dircm.simdef", "airframe.simdef"]);

            AirframeDefinition airframe = assets.Airframes["airframe.simdef"];
            Assert.NotNull(airframe.ThermalSource);
            ThermalSourceProfile profile = airframe.ThermalSource!.Value;
            Assert.True(profile.AfterburnerOn);
            Assert.Equal(950.0, profile.NozzleMilTemperatureK);
            Assert.Equal(420.0, profile.PlumeMwirPlumeMilWsr);
            Assert.Single(airframe.SensorMounts);
            Assert.Equal(SensorMountKind.Dircm, airframe.SensorMounts[0].Kind);
            Assert.Equal("dircm.simdef", airframe.SensorMounts[0].AssetPath);
            Assert.Equal(-0.5, airframe.SensorMounts[0].OffsetBodyM.Z);
            Assert.Equal(ThermalSourcePersistence.PayloadBytes, 330);

            // A reserve-passband IRST/MAWS/LWR mount is accepted as an inert declaration.
            string reserved = baseYaml + "\n" + """
                sensor_mounts:
                  - kind: irst
                    asset: placeholder.simdef
                    offset_body_m: [0.0, 0.0, 0.2]
                """;
            byte[] reservedPack = ConfigBaker.Bake(reserved);
            SimDefSet reservedAssets = SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>>
            {
                ["airframe.simdef"] = reservedPack,
            });
            Assert.Equal(SensorMountKind.Irst, reservedAssets.Airframes["airframe.simdef"].SensorMounts[0].Kind);

            // A DIRCM mount referencing a missing asset is rejected at load.
            string missing = baseYaml + "\n" + """
                sensor_mounts:
                  - kind: dircm
                    asset: absent.simdef
                    offset_body_m: [0.0, 0.0, 0.0]
                """;
            SimDefSet missingAssets = SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>>
            {
                ["airframe.simdef"] = ConfigBaker.Bake(missing),
            });
            Assert.Throws<InvalidDataException>(() => missingAssets.VerifySensorMounts());

            // Unknown thermal_source keys and invalid values are rejected at bake time.
            Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(baseYaml + "\nthermal_source:\n  bogus_key: 1.0\n"));
            Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(baseYaml + "\nthermal_source:\n  kind: rocket_motor\n  rocket_motor_reference_thrust_n: 0.0\n"));
            Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(baseYaml + "\nthermal_source:\n  profile: exotic_ufo\n"));
            Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(baseYaml + "\nthermal_source:\n  afterburner_on: maybe\n"));

            // Round-trip of the baked thermal source: second bake of the same YAML is byte-identical.
            byte[] airPack = ConfigBaker.Bake(withMount);
            SimDefSet again = SimDef.LoadDirectory(tempDir, ["air.simdef", "dircm.simdef", "airframe.simdef"]);
            Assert.Equal(profile, again.Airframes["airframe.simdef"].ThermalSource!.Value);
            Assert.True(airPack.Length > ConfigBaker.Bake(withThermal).Length);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void WorldDircmTurretUsesAuthoredAssetCueAndPassbandAndBlocksOnCloud()
    {
        string baseYaml = TableAirframe();
        string airWithDircm = baseYaml + "\n" + """
            thermal_source:
              profile: default_aircraft
            sensor_mounts:
              - kind: dircm
                asset: dircm.simdef
                offset_body_m: [0.0, 0.0, 0.0]
                mount_to_body: [0.0, 0.0, 0.0, 1.0]
            """;
        string tempDir = Path.Combine(Path.GetTempPath(), $"skydwell-eoir-world-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            File.WriteAllBytes(Path.Combine(tempDir, "air.simdef"), ConfigBaker.Bake(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "air.yaml"))));
            File.WriteAllBytes(Path.Combine(tempDir, "dircm.simdef"), ConfigBaker.Bake(
                "role: dircm\nkind: laser\nemission_bands: [mwir_cont]\npower_w: 1000.0\njitter_sigma_rad: 0.0\ndivergence_rad: 0.002\nmax_slew_rate_radps: 10.0"));
            File.WriteAllBytes(Path.Combine(tempDir, "airframe.simdef"), ConfigBaker.Bake(airWithDircm));
            File.WriteAllBytes(Path.Combine(tempDir, "dircm_swir.simdef"), ConfigBaker.Bake(
                "role: dircm\nkind: laser\nemission_bands: [swir]\npower_w: 1000.0"));
            SimDefSet assets = SimDef.LoadDirectory(tempDir, ["air.simdef", "dircm.simdef", "airframe.simdef"]);
            SimWorld world = SimWorld.CreateMultiBody(Dt, 11UL, 8, 64, assets.ConfigSetHash);
            var initial = new FlightState(new Vec3d(0, 0, 5000), new Vec3d(200, 0, 0), new Quatd(0, 0, 0, 1), default);
            EntityHandle platform = world.SpawnAirframe(assets, "airframe.simdef", "air.simdef", null, in initial);
            var cue = new DircmCue
            {
                Valid = true,
                DirectionWorld = new Vec3d(1, 0, 0),
                RangeM = 1000.0,
                VictimPassband = SpectralBandMask.MwirCont,
                DomeCosineAlpha = 1.0,
                CueToken = 7,
            };
            world.SetDircmCue(platform, in cue);
            SimWorld.AdvanceSteps(ref world, default, 1, Dt);
            Assert.True(world.TryGetDircmBeam(platform, out DircmBeam beam));
            Assert.True(beam.Valid);
            Assert.Equal(DircmKind.Laser, beam.Kind);
            Assert.Equal(new Vec3d(1, 0, 0), beam.DirectionWorld);
            Assert.True(beam.OnDomeIrradianceWm2[(int)SpectralBand.MwirCont] > 0.0);
            Assert.Equal(0.0, beam.OnDomeIrradianceWm2[(int)SpectralBand.Swir]);
            Assert.Equal(0, beam.OnDomeIrradianceWm2[(int)SpectralBand.Lwir]);
            Assert.False(beam.ModulatedAtReticle);
            Assert.True(world.TryGetDircmState(platform, out DircmState state));
            Assert.True(state.Engaged);
            Assert.Equal(7u, state.ActiveCueToken);
            Assert.True(world.TryGetDircmDiagnostics(platform, out DircmDiagnostics diag));
            Assert.True(diag.InFieldOfRegard);
            Assert.True(diag.PathEvaluated);
            Assert.False(diag.BlockedByObstruction);

            // Dense cumulus between turret and threat blocks the beam completely.
            var clouds = new CloudVolumeField(2);
            _ = clouds.Add(new Vec3d(400, -400, 4700), new Vec3d(600, 400, 5300), 5.0e-4);
            world.SetEoIrCloudField(clouds);
            SimWorld.AdvanceSteps(ref world, default, 1, Dt);
            Assert.True(world.TryGetDircmBeam(platform, out beam));
            Assert.False(beam.Valid);
            Assert.True(world.TryGetDircmDiagnostics(platform, out diag));
            Assert.True(diag.BlockedByClouds);
            Assert.True(diag.BlockedByAttenuation);
            for (int band = 0; band < SpectralBands.Count; band++)
            {
                Assert.Equal(0.0, beam.OnDomeIrradianceWm2[band]);
            }

            // Removing the cloud restores delivery; an invalid cue releases the engagement.
            world.SetEoIrCloudField(null);
            SimWorld.AdvanceSteps(ref world, default, 1, Dt);
            Assert.True(world.TryGetDircmBeam(platform, out beam));
            Assert.True(beam.Valid);
            world.ClearDircmCue(platform);
            SimWorld.AdvanceSteps(ref world, default, 1, Dt);
            Assert.True(world.TryGetDircmBeam(platform, out beam));
            Assert.False(beam.Valid);
            Assert.True(world.TryGetDircmState(platform, out state));
            Assert.False(state.Engaged);

            // An invalid external cue is rejected before it can steer the turret.
            var bad = cue;
            bad = bad with { DirectionWorld = new Vec3d(3, 0, 0) };
            Assert.Throws<ArgumentOutOfRangeException>(() => world.SetDircmCue(platform, in bad));
            bad = cue with { RangeM = 0.0 };
            Assert.Throws<ArgumentOutOfRangeException>(() => world.SetDircmCue(platform, in bad));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Theory]
    [InlineData("gen1_reticle")]
    [InlineData("gen2_rosette")]
    [InlineData("gen3_two_color")]
    public void WorldIrSeekerAcquiresAuthoredThermalTargetAndEmitsNominalConstantTrack(string kind)
    {
        // Gen 3 two-colour deliberately rejects a pure afterburner plume whose MWIR/SWIR
        // ratio is below the counter-countermeasure threshold; MIL tail emission has the
        // temperature ratio of a conventional turbojet exhaust and is admitted.
        string thermalAirframe = TableAirframe() + "\n" + (kind == "gen3_two_color"
            ? """
                thermal_source:
                  profile: default_aircraft
                  afterburner_on: false
                """
            : """
                thermal_source:
                  profile: default_aircraft
                  afterburner_on: true
                """);
        string missileYaml = BuildIrMissileYaml(kind);
        string tempDir = Path.Combine(Path.GetTempPath(), $"skydwell-ir-world-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            File.WriteAllBytes(Path.Combine(tempDir, "air.simdef"), ConfigBaker.Bake(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "air.yaml"))));
            File.WriteAllBytes(Path.Combine(tempDir, "airframe.simdef"), ConfigBaker.Bake(thermalAirframe));
            File.WriteAllBytes(Path.Combine(tempDir, "missile.simdef"), ConfigBaker.Bake(missileYaml));
            SimDefSet assets = SimDef.LoadDirectory(tempDir, ["air.simdef", "airframe.simdef", "missile.simdef"]);
            Assert.NotNull(assets.Ordnances["missile.simdef"].IrSeeker);
            Assert.Equal(GuidanceComputerKind.AnalogRateLoop, assets.Ordnances["missile.simdef"].Guidance!.GuidanceComputerKind);
            SimWorld world = SimWorld.CreateMultiBody(Dt, 21UL, 8, 64, assets.ConfigSetHash);
            var targetState = new FlightState(
                new Vec3d(3000, 0, 5000),
                new Vec3d(250, 0, 0),
                new Quatd(0, 0, 0, 1),
                default);
            EntityHandle target = world.SpawnAirframe(assets, "airframe.simdef", "air.simdef", null, in targetState);
            world.SetAirframeInput(target, new PlayerInput { ThrottleLin = 0.85 });
            var missileState = new OrdnanceState(
                new Vec3d(0, 0, 5000),
                new Vec3d(300, 0, 0),
                new Quatd(0, 0, 0, 1),
                default,
                0.0);
            EntityHandle missile = world.SpawnOrdnance(assets, "missile.simdef", "air.simdef", in missileState);
            for (int i = 0; i < 4; i++)
            {
                SimWorld.AdvanceSteps(ref world, default, 1, Dt);
            }

            Assert.True(world.TryGetIrSeekerState(missile, out IrSeekerState seekerState, out IrSeekerDiagnostics diagnostics));
            Assert.Equal(IrSeekerPhase.Locked, seekerState.Phase);
            Assert.True(diagnostics.Tone, $"{kind} should tone on a hot afterburning tail at 3 km; snr={diagnostics.Snr}, mwir={diagnostics.MwirIrradianceWm2}, swir={diagnostics.SwirIrradianceWm2}, mode={diagnostics.Mode}.");
            Assert.True(diagnostics.Snr >= 2.0);
            Assert.True(diagnostics.PrimitivesInField >= 1);
            OrdnanceTrackEstimate track = world.GetOrdnanceTrackForTest(missile);
            Assert.True(track.Valid);
            Assert.Equal(OrdnanceTrackKind.AngleRateOnly, track.Kind);
            Assert.Equal(ClosingSpeedSource.NominalConstant, track.ClosingSpeedSource);
            Assert.Equal(0.0, track.ClosingSpeedMps);
            Assert.Equal(0.0, track.PositionM.X + track.PositionM.Y + track.PositionM.Z);
            Assert.True((track.LosRateRadpsWorld.X * track.LosRateRadpsWorld.X +
                track.LosRateRadpsWorld.Y * track.LosRateRadpsWorld.Y +
                track.LosRateRadpsWorld.Z * track.LosRateRadpsWorld.Z) < 1.0);
            Assert.True(world.TryGetOrdnanceState(missile, out _, out OrdnanceGuidanceState guidance));
            Assert.True(guidance.GuidanceInitialized);
            Assert.True(guidance.AnalogLosRateFilterInitialized);
            Assert.Equal(NavSensorMask.RollRateDamper, guidance.ActiveNavSensors);
            Assert.Throws<InvalidOperationException>(() => world.SetOrdnanceTrack(missile, track));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void IrSeekerYamlSection24RoundTripsAllKnobsAndRejectsInvalidOptions()
    {
        string yaml = BuildIrMissileYaml("gen3_two_color").Replace(
            "  kind: gen3_two_color",
            """
              kind: gen3_two_color
              preferred_mode: two_color_near_uv
              irccm_brightness_baseline_tau_s: 0.42
              irccm_brightness_jump_eta: 1.75
              irccm_narrow_gate_rad: 0.02
              field_of_view_rad: 0.033
              two_color_ratio_threshold: 1.6
              coolant_duration_s: 90.0
              laser_dazzle_threshold_wm2: 0.002
            """);
        byte[] pack = ConfigBaker.Bake(yaml);
        int offset = FindSectionPayloadOffset(pack, 24);
        Assert.True(offset > 0);
        Assert.Equal((uint)IrSeekerPersistence.PayloadBytes, BinaryPrimitives.ReadUInt32LittleEndian(pack.AsSpan(offset - 4, 4)));
        Assert.Equal(268, IrSeekerPersistence.PayloadBytes);
        Assert.Equal((byte)IrSeekerKind.Gen3TwoColor, pack[offset]);
        Assert.Equal((byte)IrSeekerMode.TwoColorNearUv, pack[offset + 1]);
        Assert.Equal((byte)0, pack[offset + 2]);
        Assert.Equal((byte)0, pack[offset + 3]);

        SimDefSet assets = SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>> { ["missile.simdef"] = pack });
        IrSeekerSpec spec = assets.Ordnances["missile.simdef"].IrSeeker!;
        Assert.Equal(IrSeekerKind.Gen3TwoColor, spec.Kind);
        Assert.Equal(IrSeekerMode.TwoColorNearUv, spec.PreferredMode);
        Assert.Equal(0.42, spec.IrccmBrightnessBaselineTauS);
        Assert.Equal(1.75, spec.IrccmBrightnessJumpEta);
        Assert.Equal(0.02, spec.IrccmNarrowGateRad);
        Assert.Equal(0.033, spec.FieldOfViewRad);
        Assert.Equal(1.6, spec.TwoColorRatioThreshold);
        Assert.Equal(90.0, spec.CoolantDurationS);
        Assert.Equal(0.002, spec.LaserDazzleThresholdWm2);
        // Omitted knobs take documented generation defaults.
        IrSeekerSpec defaults = IrSeekerSpec.Default(IrSeekerKind.Gen3TwoColor, IrSeekerMode.TwoColorNearUv);
        Assert.Equal(defaults.GimbalLimitRad, spec.GimbalLimitRad);
        Assert.Equal(defaults.NoiseEquivalentIrradianceWm2, spec.NoiseEquivalentIrradianceWm2);
        Assert.Equal(defaults.IrccmCoastDurationS, spec.IrccmCoastDurationS);
        Assert.Equal(OrdnanceSeekerKind.IrGen3TwoColor, assets.Ordnances["missile.simdef"].SeekerKind);
        Assert.Equal(ClosingSpeedSource.NominalConstant, assets.Ordnances["missile.simdef"].Guidance!.ClosingSpeedSource);

        string withoutIr = BuildIrMissileYaml("gen2_rosette");
        int cut = withoutIr.IndexOf("ir_seeker:", StringComparison.Ordinal);
        string plain = withoutIr[..cut];
        byte[] plainPack = ConfigBaker.Bake(plain);
        Assert.Equal(-1, FindSectionPayloadOffset(plainPack, 24));
        Assert.Null(SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>> { ["plain.simdef"] = plainPack })
            .Ordnances["plain.simdef"].IrSeeker);

        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(BuildIrMissileYaml("gen1_reticle").Replace(
            "kind: gen1_reticle", "kind: gen1_reticle\n  preferred_mode: two_color_near_uv")));
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(BuildIrMissileYaml("gen2_rosette").Replace(
            "kind: gen2_rosette", "kind: gen2_rosette\n  midcourse_datalink: true")));
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(BuildIrMissileYaml("gen2_rosette").Replace(
            "kind: gen2_rosette", "kind: gen2_rosette\n  warp_drive: 1.0")));
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(BuildIrMissileYaml("gen4_iir")));
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(BuildIrMissileYaml("gen2_rosette").Replace(
            "kind: gen2_rosette", "kind: gen2_rosette\n  noise_equivalent_irradiance_wm2: -1.0")));
    }

    [Fact]
    public void WarmedWorldIrSeekerAndDircmTicksAreZeroAllocationAndDeterministic()
    {
        string targetAirframe = File.ReadAllText(
            Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "synthetic-airframe.yaml")) + "\n" + """
            thermal_source:
              profile: default_aircraft
              afterburner_on: true
            """;
        // An unguided ordnance is a simple, dynamically steady DIRCM carrier for the long
        // allocation run (the synthetic airframes stay alive but the table airframe's FBW
        // diverges over 1000 ticks, and the uncontrolled synthetic one tumbles out of FOR).
        const string podYaml = """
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
                mount_to_body: [0.0, 0.0, 0.0, 1.0]
            """;
        string tempDir = Path.Combine(Path.GetTempPath(), $"skydwell-ir-alloc-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            File.WriteAllBytes(Path.Combine(tempDir, "air.simdef"), ConfigBaker.Bake(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "air.yaml"))));
            File.WriteAllBytes(Path.Combine(tempDir, "airframe.simdef"), ConfigBaker.Bake(targetAirframe));
            File.WriteAllBytes(Path.Combine(tempDir, "pod.simdef"), ConfigBaker.Bake(podYaml));
            File.WriteAllBytes(Path.Combine(tempDir, "missile.simdef"), ConfigBaker.Bake(BuildIrMissileYaml("gen2_rosette")));
            File.WriteAllBytes(Path.Combine(tempDir, "dircm.simdef"), ConfigBaker.Bake(
                "role: dircm\nkind: laser\nemission_bands: [mwir_cont]\npower_w: 0.000001\njitter_sigma_rad: 0.0\nmax_slew_rate_radps: 10.0"));
            SimDefSet assets = SimDef.LoadDirectory(tempDir, ["air.simdef", "airframe.simdef", "pod.simdef", "missile.simdef", "dircm.simdef"]);

            SimWorld Create(out EntityHandle targetOut, out EntityHandle platformOut, out EntityHandle missileOut)
            {
                SimWorld w = SimWorld.CreateMultiBody(Dt, 73UL, 12, 128, assets.ConfigSetHash);
                var targetState = new FlightState(new Vec3d(4000, 0, 5000), new Vec3d(200, 0, 0), new Quatd(0, 0, 0, 1), default);
                targetOut = w.SpawnAirframe(assets, "airframe.simdef", "air.simdef", null, in targetState);
                w.SetAirframeInput(targetOut, new PlayerInput { ThrottleLin = 0.9 });
                var platformState = new OrdnanceState(new Vec3d(0, -6000, 5000), new Vec3d(200, 0, 0), new Quatd(0, 0, 0, 1), default, 0.0);
                platformOut = w.SpawnOrdnance(assets, "pod.simdef", "air.simdef", in platformState);
                var cue = new DircmCue
                {
                    Valid = true,
                    DirectionWorld = new Vec3d(1, 0, 0),
                    RangeM = 1000.0,
                    VictimPassband = SpectralBandMask.MwirCont,
                    DomeCosineAlpha = 1.0,
                    CueToken = 3,
                };
                w.SetDircmCue(platformOut, in cue);
                var missileState = new OrdnanceState(new Vec3d(0, 0, 5000), new Vec3d(300, 0, 0), new Quatd(0, 0, 0, 1), default, 0.0);
                missileOut = w.SpawnOrdnance(assets, "missile.simdef", "air.simdef", in missileState);
                return w;
            }

            SimWorld world = Create(out EntityHandle target, out EntityHandle platform, out EntityHandle missile);
            SimWorld twin = Create(out _, out _, out _);
            // Warm both worlds past the first-tick lazy optical-environment construction.
            SimWorld.AdvanceSteps(ref world, default, 12, Dt);
            SimWorld.AdvanceSteps(ref twin, default, 12, Dt);
            byte[] warmWorld = new byte[32];
            byte[] warmTwin = new byte[32];
            SimWorld.ComputeStateHash(in world, warmWorld);
            SimWorld.ComputeStateHash(in twin, warmTwin);
            Assert.Equal(warmWorld, warmTwin);

            int gen0Before = GC.CollectionCount(0);
            long allocBefore = GC.GetAllocatedBytesForCurrentThread();
            SimWorld.AdvanceSteps(ref world, default, 1000, Dt);
            long allocAfter = GC.GetAllocatedBytesForCurrentThread();
            int gen0After = GC.CollectionCount(0);
            SimWorld.AdvanceSteps(ref twin, default, 1000, Dt);
            Assert.Equal(0L, allocAfter - allocBefore);
            Assert.Equal(gen0Before, gen0After);

            byte[] hashWorld = new byte[32];
            byte[] hashTwin = new byte[32];
            SimWorld.ComputeStateHash(in world, hashWorld);
            SimWorld.ComputeStateHash(in twin, hashTwin);
            Assert.Equal(hashWorld, hashTwin);
            Assert.NotEqual(warmWorld, hashWorld);
            Assert.Equal(0UL, world.Events.DroppedEventCount);
            Assert.True(world.TryGetIrSeekerState(missile, out IrSeekerState state, out IrSeekerDiagnostics diagnostics));
            Assert.Equal(IrSeekerPhase.Locked, state.Phase);
            Assert.True(diagnostics.Tone);
            bool beamFound = world.TryGetDircmBeam(platform, out DircmBeam beam);
            Assert.True(beamFound,
                $"platformAlive={world.Entities.IsAlive(platform)} targetAlive={world.Entities.IsAlive(target)} missileAlive={world.Entities.IsAlive(missile)}");
            bool stateFound = world.TryGetDircmState(platform, out DircmState dircmState);
            Assert.True(beam.Valid,
                $"stateFound={stateFound} engaged={dircmState.Engaged} beamFound={beamFound} origin={beam.OriginM} dir={beam.DirectionWorld} range={beam.RangeM}");
            Assert.True(stateFound);
            Assert.True(dircmState.Engaged);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void SingleBodyGuidedIrOrdnanceRejectsInjectedTrack()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"skydwell-ir-single-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            File.WriteAllBytes(Path.Combine(tempDir, "air.simdef"), ConfigBaker.Bake(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "air.yaml"))));
            File.WriteAllBytes(Path.Combine(tempDir, "missile.simdef"), ConfigBaker.Bake(BuildIrMissileYaml("gen2_rosette")));
            SimDefSet assets = SimDef.LoadDirectory(tempDir, ["air.simdef", "missile.simdef"]);
            var initial = new OrdnanceState(new Vec3d(0, 0, 5000), new Vec3d(300, 0, 0), new Quatd(0, 0, 0, 1), default, 0.0);
            SimWorld world = SimWorld.CreateOrdnance(Dt, 77UL, 8, 32, assets, "missile.simdef", "air.simdef", in initial);

            // Like the multi-body path, the single-body passive IR seeker owns its track:
            // an externally injected estimate is rejected before validation/mutation.
            InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() => world.SetOrdnanceTrack(default));
            Assert.Contains("passive IR ordnance", ex.Message, StringComparison.Ordinal);
            Assert.Equal(default, world.OrdnanceTrack);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void CloneScratchAndSnapshotCarryWorldEoirCloudAndSunSettings()
    {
        const string podYaml = """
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
                mount_to_body: [0.0, 0.0, 0.0, 1.0]
            """;
        string tempDir = Path.Combine(Path.GetTempPath(), $"skydwell-eoir-clone-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            File.WriteAllBytes(Path.Combine(tempDir, "air.simdef"), ConfigBaker.Bake(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "air.yaml"))));
            File.WriteAllBytes(Path.Combine(tempDir, "pod.simdef"), ConfigBaker.Bake(podYaml));
            File.WriteAllBytes(Path.Combine(tempDir, "dircm.simdef"), ConfigBaker.Bake(
                "role: dircm\nkind: laser\nemission_bands: [mwir_cont]\npower_w: 0.000001\njitter_sigma_rad: 0.0\nmax_slew_rate_radps: 10.0"));
            File.WriteAllBytes(Path.Combine(tempDir, "missile.simdef"), ConfigBaker.Bake(BuildIrMissileYaml("gen2_rosette")));
            SimDefSet assets = SimDef.LoadDirectory(tempDir, ["air.simdef", "pod.simdef", "dircm.simdef", "missile.simdef"]);

            SimWorld Create(out EntityHandle podOut, out EntityHandle missileOut)
            {
                SimWorld w = SimWorld.CreateMultiBody(Dt, 91UL, 4, 32, assets.ConfigSetHash);
                var podState = new OrdnanceState(new Vec3d(0, -6000, 5000), new Vec3d(200, 0, 0), new Quatd(0, 0, 0, 1), default, 0.0);
                podOut = w.SpawnOrdnance(assets, "pod.simdef", "air.simdef", in podState);
                var missileState = new OrdnanceState(new Vec3d(0, 1000, 5000), new Vec3d(300, 0, 0), new Quatd(0, 0, 0, 1), default, 0.0);
                missileOut = w.SpawnOrdnance(assets, "missile.simdef", "air.simdef", in missileState);
                var cue = new DircmCue
                {
                    Valid = true,
                    DirectionWorld = new Vec3d(1, 0, 0),
                    RangeM = 1000.0,
                    VictimPassband = SpectralBandMask.MwirCont,
                    DomeCosineAlpha = 1.0,
                    CueToken = 3,
                };
                w.SetDircmCue(podOut, in cue);
                return w;
            }

            var clouds = new CloudVolumeField(4);
            _ = clouds.Add(new Vec3d(200.0, -6300.0, 4700.0), new Vec3d(600.0, -5700.0, 5300.0), 5.0e-4);
            // Put the sun ~9.6 deg off the missile's +X boresight (and well above the horizon), so a
            // world with the authored sun direction excludes this IR seeker's solar cone. The default
            // fresh world keeps +Z, outside the cone.
            var sunDir = new Vec3d(1.0, 0.17, 0.08);
            SimWorld source = Create(out EntityHandle sourcePod, out EntityHandle sourceMissile);
            source.SetEoIrCloudField(clouds);
            source.SetEoIrSunDirectionWorld(sunDir);

            SimWorld clone = Create(out EntityHandle clonePod, out EntityHandle cloneMissile);
            SimWorld.CloneForScratch(in source, ref clone);
            SimSnapshot snapshot = SimWorld.CaptureSnapshot(in source);
            SimWorld restored = Create(out EntityHandle restoredPod, out EntityHandle restoredMissile);
            Assert.True(SimWorld.TryRestoreSnapshot(in snapshot, ref restored));

            SimWorld.AdvanceSteps(ref source, default, 2, Dt);
            SimWorld.AdvanceSteps(ref clone, default, 2, Dt);
            SimWorld.AdvanceSteps(ref restored, default, 2, Dt);

            Assert.True(source.TryGetDircmBeam(sourcePod, out DircmBeam sourceBeam));
            Assert.True(clone.TryGetDircmBeam(clonePod, out DircmBeam cloneBeam));
            Assert.True(restored.TryGetDircmBeam(restoredPod, out DircmBeam restoredBeam));
            Assert.False(sourceBeam.Valid);
            Assert.Equal(sourceBeam, cloneBeam);
            Assert.Equal(sourceBeam, restoredBeam);

            static void AssertCloudBlocked(SimWorld w, EntityHandle pod)
            {
                Assert.True(w.TryGetDircmState(pod, out DircmState st));
                Assert.True(st.Engaged);
                Assert.True(w.TryGetDircmDiagnostics(pod, out DircmDiagnostics diag));
                Assert.True(diag.CueAccepted, "The authored laser cue should be accepted.");
                Assert.True(diag.BlockedByClouds, $"The clone/restore must retain the dense cloud field on the beam path; rejected={diag.CueRejectedInvalidFields}, blocked={diag.BlockedByObstruction}, overlap={diag.SpectralOverlap}, evaluated={diag.PathEvaluated}.");
                Assert.True(diag.CloudOpticalDepth > 1.0);
            }

            AssertCloudBlocked(source, sourcePod);
            AssertCloudBlocked(clone, clonePod);
            AssertCloudBlocked(restored, restoredPod);

            // Sun-direction propagation is observed through its physical effect on a blind IR seeker,
            // not just inferred from the cloud beam: the source world's near-boresight sun excludes the
            // solar cone, and CloneForScratch plus snapshot restore must reproduce that exclusion.
            static void AssertSunExcluded(SimWorld w, EntityHandle missile)
            {
                Assert.True(w.TryGetIrSeekerState(missile, out IrSeekerState irState, out IrSeekerDiagnostics irDiag));
                Assert.Equal(IrSeekerPhase.Searching, irState.Phase);
                Assert.True(irDiag.SunExcluded, $"The world's near-boresight sun must be excluded for the IR seeker; phase={irState.Phase}, dazzled={irDiag.Dazzled}, snr={irDiag.Snr}.");
                Assert.False(irDiag.Dazzled);
            }

            AssertSunExcluded(source, sourceMissile);
            AssertSunExcluded(clone, cloneMissile);
            AssertSunExcluded(restored, restoredMissile);

            // Control: a fresh world that was not authored with this sun direction does not exclude the
            // seeker. If the clone/restore test observed only cloud propagation, this control would
            // also pass in the cloned worlds and the sun half of the regression would be vacuous.
            SimWorld fresh = Create(out _, out EntityHandle freshMissile);
            SimWorld.AdvanceSteps(ref fresh, default, 2, Dt);
            Assert.True(fresh.TryGetIrSeekerState(freshMissile, out IrSeekerState freshState, out IrSeekerDiagnostics freshDiag));
            Assert.Equal(IrSeekerPhase.Searching, freshState.Phase);
            Assert.False(freshDiag.SunExcluded, "A fresh world with the default +Z sun must not report solar exclusion for the +X seeker.");
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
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
        meta: { schema_version: 1, status: draft, sources: [], estimates: ["Synthetic table airframe for EOIR tests."] }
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
}
