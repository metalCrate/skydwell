using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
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
              nozzle_mil_temperature_k: 750.0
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
            Assert.Equal(750.0, profile.NozzleMilTemperatureK);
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
            // Inverted nozzle temperature ordering (T_idle <= T_mil <= T_ab) is rejected at bake time.
            Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(baseYaml + "\nthermal_source:\n  profile: default_aircraft\n  nozzle_mil_temperature_k: 950.0\n"));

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
        // Calibrated DefaultAircraft afterburner tail: the hot AB tail is now tracked by all three
        // generations (Gen 3 admits every AB-tail primitive at ratio > 1.5). The uncooled Gen 1
        // reticle remains tail-aspect-only and needs the target to close inside its SWIR range:
        // measured SNR 1.53 at 3 km on tick 1, first Locked as closure lifts SNR past 2.0. The
        // motorized missile is therefore advanced until each generation establishes lock instead
        // of asserting a first-tick lock for Gen 1.
        string thermalAirframe = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "synthetic-airframe.yaml")) + "\n" + """
            thermal_source:
              profile: default_aircraft
              afterburner_on: true
            """;
        string missileYaml = BuildIrMissileYaml(kind, motor: true);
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
            IrSeekerPhase firstTickPhase = IrSeekerPhase.Searching;
            double firstTickSnr = 0.0;
            int firstLockStep = -1;
            int firstToneStep = -1;
            for (int step = 1; step <= 180; step++)
            {
                SimWorld.AdvanceSteps(ref world, default, 1, Dt);
                Assert.True(world.TryGetIrSeekerState(missile, out IrSeekerState sampleState, out IrSeekerDiagnostics sampleDiag));
                if (step == 1)
                {
                    firstTickPhase = sampleState.Phase;
                    firstTickSnr = sampleDiag.Snr;
                }

                if (sampleDiag.Tone && firstToneStep < 0)
                {
                    firstToneStep = step;
                }

                if (sampleState.Phase == IrSeekerPhase.Locked)
                {
                    firstLockStep = step;
                    break;
                }
            }

            Assert.True(firstLockStep > 0, $"{kind} never locked inside 180 ticks; first-tick phase={firstTickPhase}, snr={firstTickSnr:F3}.");
            if (kind == "gen1_reticle")
            {
                // Measured calibration behaviour: the 3 km AB tail starts below Gen 1's SNR 2.0
                // acquisition threshold and only locks after the missile closes the range.
                Assert.Equal(IrSeekerPhase.Searching, firstTickPhase);
                Assert.True(firstTickSnr < 2.0, $"Gen 1 AB-tail tick-1 SNR should be below 2.0 at 3 km, got {firstTickSnr:F4}.");
                Assert.True(firstLockStep > 1, "Gen 1 must not lock on the first tick at this range.");
            }
            else
            {
                Assert.Equal(IrSeekerPhase.Locked, firstTickPhase);
                Assert.Equal(1, firstLockStep);
            }

            // The seeker publishes its track at the end of a tick; guidance consumes it on the next
            // tick, so advance once more before asserting the guidance filter consumed a valid track.
            SimWorld.AdvanceSteps(ref world, default, 1, Dt);
            Assert.True(world.TryGetIrSeekerState(missile, out IrSeekerState seekerState, out IrSeekerDiagnostics diagnostics));
            Assert.Equal(IrSeekerPhase.Locked, seekerState.Phase);
            Assert.True(diagnostics.Tone, $"{kind} should tone on a hot afterburning tail at 3 km; snr={diagnostics.Snr}, mwir={diagnostics.MwirIrradianceWm2}, swir={diagnostics.SwirIrradianceWm2}, mode={diagnostics.Mode}.");
            Assert.True(diagnostics.Snr >= 2.0);
            Assert.True(diagnostics.PrimitivesInField >= 1);
            Assert.True(firstToneStep >= 1 && firstToneStep <= firstLockStep);
            switch (kind)
            {
                case "gen1_reticle":
                    // Gen 1 is an uncooled SWIR reticle: MWIR is masked and only SWIR drives the tone.
                    Assert.Equal(0.0, diagnostics.MwirIrradianceWm2);
                    Assert.True(diagnostics.SwirIrradianceWm2 > 0.0);
                    Assert.Equal(0.0, diagnostics.Ratio);
                    break;
                case "gen2_rosette":
                    // Gen 2 is an all-aspect MWIR rosette: SWIR is masked.
                    Assert.Equal(0.0, diagnostics.SwirIrradianceWm2);
                    Assert.True(diagnostics.MwirIrradianceWm2 > 0.0);
                    Assert.Equal(0.0, diagnostics.Ratio);
                    break;
                default:
                    // Gen 3 two-colour: the calibrated AB tail is admitted, not rejected.
                    Assert.True(diagnostics.MwirIrradianceWm2 > 0.0);
                    Assert.True(diagnostics.SwirIrradianceWm2 > 0.0);
                    Assert.True(diagnostics.Ratio >= 1.5, $"Gen 3 AB tail should be admitted at ratio >= 1.5, got {diagnostics.Ratio:F4}.");
                    Assert.Equal(0, diagnostics.SpectralRejectedPrimitives);
                    break;
            }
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
        // Authored legacy field_of_view_rad 0.033 is narrower than the Gen 3 kind IFOV default
        // (0.035). No new key is authored, so the pack stays byte-identical to the legacy section-24
        // format (no section 26); loading reconstructs IFOV = min(kind default, persisted scan FOV).
        Assert.Equal(-1, FindSectionPayloadOffset(pack, 26));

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
        Assert.Equal(0.035, defaults.IfovRad);
        Assert.Equal(0.033, spec.IfovRad);
        Assert.Equal(spec.FieldOfViewRad, spec.ScanFovRad);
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
        // Gen4Iir is accepted from Phase 4C onward; its full section-27 round-trip and
        // capability validation live in Phase4CIirRasterizerTests.
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(BuildIrMissileYaml("gen2_rosette").Replace(
            "kind: gen2_rosette", "kind: gen2_rosette\n  noise_equivalent_irradiance_wm2: -1.0")));
    }

    [Fact]
    public void IrSeekerIfovYamlSection26RoundTripsAndLegacySection24PacksLoadWithKindDefaults()
    {
        // Explicit non-default IFOV: scan 0.04 rad, instantaneous detector IFOV 0.012 rad. Section 24
        // still carries the full 268-byte / 33-double legacy payload (scan FOV in its legacy slot);
        // the non-default IFOV travels in the optional 8-byte section 26.
        string explicitGen3 = BuildIrMissileYaml("gen3_two_color").Replace(
            "  kind: gen3_two_color",
            "  kind: gen3_two_color\n  scan_fov_rad: 0.04\n  ifov_rad: 0.012");
        byte[] explicitPack = ConfigBaker.Bake(explicitGen3);
        int section24 = FindSectionPayloadOffset(explicitPack, 24);
        int section26 = FindSectionPayloadOffset(explicitPack, 26);
        Assert.True(section24 > 0);
        Assert.True(section26 > 0);
        Assert.Equal(268, IrSeekerPersistence.PayloadBytes);
        Assert.Equal(33, IrSeekerPersistence.DoubleCount);
        Assert.Equal((uint)IrSeekerPersistence.PayloadBytes, BinaryPrimitives.ReadUInt32LittleEndian(explicitPack.AsSpan(section24 - 4, 4)));
        Assert.Equal(0.04, BitConverter.ToDouble(explicitPack.AsSpan(section24 + 4 + (7 * sizeof(double)), sizeof(double))));
        Assert.Equal((uint)IrSeekerDetectorPersistence.PayloadBytes, BinaryPrimitives.ReadUInt32LittleEndian(explicitPack.AsSpan(section26 - 4, 4)));
        Assert.Equal(0.012, BitConverter.ToDouble(explicitPack.AsSpan(section26, sizeof(double))));
        IrSeekerSpec explicitSpec = SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>> { ["missile.simdef"] = explicitPack })
            .Ordnances["missile.simdef"].IrSeeker!;
        Assert.Equal(0.04, explicitSpec.FieldOfViewRad);
        Assert.Equal(0.04, explicitSpec.ScanFovRad);
        Assert.Equal(0.012, explicitSpec.IfovRad);
        Assert.Equal(explicitPack, ConfigBaker.Bake(explicitGen3));

        // Unmodified Gen 3 and Gen 2 packs emit section 24 only (no section 26) and load with the
        // generation's kind-specific IFOV default: 0.035 rad for Gen 3, 0.007 rad for Gen 2.
        Assert.Equal(0.035, IrSeekerSpec.Default(IrSeekerKind.Gen3TwoColor).IfovRad);
        Assert.Equal(0.007, IrSeekerSpec.Default(IrSeekerKind.Gen2Rosette).IfovRad);
        foreach (string kind in new[] { "gen2_rosette", "gen3_two_color" })
        {
            byte[] defaultPack = ConfigBaker.Bake(BuildIrMissileYaml(kind));
            Assert.Equal(-1, FindSectionPayloadOffset(defaultPack, 26));
            IrSeekerSpec loaded = SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>> { ["missile.simdef"] = defaultPack })
                .Ordnances["missile.simdef"].IrSeeker!;
            IrSeekerKind expectedKind = kind == "gen2_rosette" ? IrSeekerKind.Gen2Rosette : IrSeekerKind.Gen3TwoColor;
            IrSeekerSpec defaults = IrSeekerSpec.Default(expectedKind);
            Assert.Equal(defaults.FieldOfViewRad, loaded.FieldOfViewRad);
            Assert.Equal(defaults.IfovRad, loaded.IfovRad);
            Assert.Equal(defaultPack, ConfigBaker.Bake(BuildIrMissileYaml(kind)));
        }

        // An authored IFOV equal to the kind default is not persisted in section 26.
        byte[] explicitDefault = ConfigBaker.Bake(BuildIrMissileYaml("gen2_rosette").Replace(
            "  kind: gen2_rosette", "  kind: gen2_rosette\n  ifov_rad: 0.007"));
        Assert.Equal(-1, FindSectionPayloadOffset(explicitDefault, 26));

        // Legacy section-24-only compatibility: an asset authoring only the pre-existing narrow
        // field_of_view_rad (0.033 rad on Gen 3) emits no section 26 and loads with that value as
        // the scan gate and IFOV clamped to the legacy gate because it is narrower than 0.035.
        string narrowGen3 = BuildIrMissileYaml("gen3_two_color").Replace(
            "  kind: gen3_two_color",
            "  kind: gen3_two_color\n  field_of_view_rad: 0.033");
        byte[] narrowPack = ConfigBaker.Bake(narrowGen3);
        Assert.Equal(-1, FindSectionPayloadOffset(narrowPack, 26));
        Assert.True(FindSectionPayloadOffset(narrowPack, 24) > 0);
        Assert.Equal(narrowPack, ConfigBaker.Bake(narrowGen3));
        SimDefSet legacyAsset = SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>> { ["legacy.simdef"] = narrowPack });
        IrSeekerSpec legacySpec = legacyAsset.Ordnances["legacy.simdef"].IrSeeker!;
        Assert.Equal(0.033, legacySpec.FieldOfViewRad);
        Assert.Equal(0.033, legacySpec.IfovRad);

        // An explicit IFOV that merely repeats the legacy reconstruction is also not persisted:
        // section 24 alone already loads the same effective 0.033 rad value.
        byte[] redundantIfovPack = ConfigBaker.Bake(BuildIrMissileYaml("gen3_two_color").Replace(
            "  kind: gen3_two_color",
            "  kind: gen3_two_color\n  field_of_view_rad: 0.033\n  ifov_rad: 0.033"));
        Assert.Equal(-1, FindSectionPayloadOffset(redundantIfovPack, 26));
        Assert.Equal(narrowPack, redundantIfovPack);

        // A genuinely different explicit IFOV on the same narrow scan FOV is persisted in
        // section 26 (0.032 rad differs from the 0.033 rad legacy reconstruction).
        byte[] narrowOverridePack = ConfigBaker.Bake(BuildIrMissileYaml("gen3_two_color").Replace(
            "  kind: gen3_two_color",
            "  kind: gen3_two_color\n  field_of_view_rad: 0.033\n  ifov_rad: 0.032"));
        int narrowOverride26 = FindSectionPayloadOffset(narrowOverridePack, 26);
        Assert.True(narrowOverride26 > 0);
        Assert.Equal(0.032, BitConverter.ToDouble(narrowOverridePack.AsSpan(narrowOverride26, sizeof(double))));
        IrSeekerSpec narrowOverrideSpec = SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>> { ["override.simdef"] = narrowOverridePack })
            .Ordnances["override.simdef"].IrSeeker!;
        Assert.Equal(0.033, narrowOverrideSpec.FieldOfViewRad);
        Assert.Equal(0.032, narrowOverrideSpec.IfovRad);

        // A section-24-only legacy Gen 2 pack (no detector extension) keeps the kind default IFOV.
        byte[] legacyGen2 = ConfigBaker.Bake(BuildIrMissileYaml("gen2_rosette"));
        Assert.Equal(-1, FindSectionPayloadOffset(legacyGen2, 26));
        IrSeekerSpec legacyGen2Spec = SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>> { ["legacy.simdef"] = legacyGen2 })
            .Ordnances["legacy.simdef"].IrSeeker!;
        Assert.Equal(0.035, legacyGen2Spec.FieldOfViewRad);
        Assert.Equal(0.007, legacyGen2Spec.IfovRad);

        // Malformed IFOV authoring is rejected at bake time.
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(BuildIrMissileYaml("gen2_rosette").Replace(
            "  kind: gen2_rosette", "  kind: gen2_rosette\n  ifov_rad: 0.05")));
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(BuildIrMissileYaml("gen3_two_color").Replace(
            "  kind: gen3_two_color", "  kind: gen3_two_color\n  scan_fov_rad: 0.04\n  ifov_rad: 0.0")));
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(BuildIrMissileYaml("gen3_two_color").Replace(
            "  kind: gen3_two_color", "  kind: gen3_two_color\n  field_of_view_rad: 0.035\n  scan_fov_rad: 0.035")));
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(BuildIrMissileYaml("gen2_rosette").Replace(
            "  kind: gen2_rosette", "  kind: gen2_rosette\n  scan_fov_rad: 0.02\n  ifov_rad: 0.035")));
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
            // Warm both measured worlds past the first-tick lazy optical-environment construction.
            SimWorld.AdvanceSteps(ref world, default, 12, Dt);
            SimWorld.AdvanceSteps(ref twin, default, 12, Dt);
            // Also drive a throwaway third world long enough to push the per-tick sensor, guidance,
            // atmosphere and hash helpers past tiered-JIT promotion thresholds. Without this, the
            // first measured run after a fresh build occasionally attributed a one-off 2.8-3.6 KB
            // runtime/JIT allocation to the measuring thread; the measured worlds stay at tick 12.
            SimWorld jitWarm = Create(out _, out _, out _);
            SimWorld.AdvanceSteps(ref jitWarm, default, 600, Dt);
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

    // ------------------------------------------------------------------ closed-loop IR world tests
    //
    // Headless multi-body SimWorld flights: a synthetic stable airframe carrying the calibrated
    // default_aircraft thermal template flies at 220 m/s, 5 km altitude, 0.85 throttle; a motorized
    // 85 kg IR missile (4 s boost, analog rate loop with nominal 800 m/s closing speed, 12 m
    // proximity warhead with 2 m target radius) is launched 1.5 km astern in the target's tail
    // aspect. Flares are real ballistic entities released by SimWorld.DispenseFlare from the live
    // target. All values quoted in assertions were measured on the frozen calibration build.

    [Theory]
    [InlineData("gen1_reticle")]
    [InlineData("gen2_rosette")]
    [InlineData("gen3_two_color")]
    public void ClosedLoopGuidedIrMissilesInterceptAfterburningTargetWithoutFlares(string kind)
    {
        SimDefSet assets = LoadClosedLoopAssets(kind);
        ClosedLoopFlight armed = RunClosedLoopFlight(assets, afterburning: true, maxSteps: 900, hasWarhead: true);
        Assert.True(armed.TargetDestroyed, $"{kind} baseline must destroy the afterburning target without flares. {Describe(armed)}");
        Assert.True(armed.SawFuzeTriggered, $"{kind} baseline must emit a proximity fuze event. {Describe(armed)}");
        Assert.True(armed.SawEntityDestroyedTarget, $"{kind} baseline must emit the target-destroyed event. {Describe(armed)}");
        Assert.True(armed.SawSweptCpaReason || armed.SawDirectImpact, $"{kind} proximity fuze must report a swept-CPA or direct-impact reason. {Describe(armed)}");
        Assert.True(armed.EverTone && armed.EverLocked && armed.FirstLockStep == 1, $"{kind} baseline must tone and lock on tick 1 against the AB tail. {Describe(armed)}");
        Assert.True(armed.MinSweptCpaM <= ProximityRadiusM, $"{kind} armed baseline swept CPA must fall inside the {ProximityRadiusM} m warhead radius. {Describe(armed)}");
        Assert.True(armed.MinDistanceM <= ProximityRadiusM + 1.0, $"{kind} armed baseline terminal range must reach the proximity envelope. {Describe(armed)}");

        // Same trajectory without a warhead: the missile flies through the closest point, so the
        // exact geometric swept CPA over the crossing segment is recorded instead of fuze range.
        ClosedLoopFlight flyby = RunClosedLoopFlight(assets, afterburning: true, maxSteps: 900, hasWarhead: false);
        Assert.False(flyby.TargetDestroyed, $"{kind} no-warhead control must not destroy the target. {Describe(flyby)}");
        Assert.True(flyby.TargetAliveAtEnd && flyby.MissileAliveAtEnd, $"{kind} no-warhead control should fly past with both aircraft alive. {Describe(flyby)}");
        Assert.True(flyby.EverTone && flyby.EverLocked, $"{kind} no-warhead control must acquire the same seeker track. {Describe(flyby)}");
        Assert.True(double.IsFinite(flyby.MinSweptCpaM) && flyby.MinSweptCpaM >= 0.0, $"{kind} expected a finite swept CPA. {Describe(flyby)}");
        Assert.True(flyby.MinSweptCpaM <= ProximityRadiusM, $"{kind} clear-sky flyby swept CPA must be inside the {ProximityRadiusM} m warhead radius. {Describe(flyby)}");
        Assert.True(flyby.MinDistanceM <= ProximityRadiusM, $"{kind} clear-sky flyby minimum range must be inside the warhead radius. {Describe(flyby)}");
    }

    [Fact]
    public void MtvFlareSalvoSeducesGen1ReticleWhileGen3TwoColorRejectsItAndStillIntercepts()
    {
        // Gen 1: four physical MTV flares (SWIR 400 / MWIR_Cont 246 / MWIR_Plume 0 / LWIR 100 W/sr)
        // ejected laterally from the target at 15 m/s when the missile reaches 1100 m. The uncooled
        // reticle has no IRCCM and is captured by the flare cluster.
        SimDefSet gen1Assets = LoadClosedLoopAssets("gen1_reticle");
        ClosedLoopFlight gen1Baseline = RunClosedLoopFlight(gen1Assets, afterburning: true, maxSteps: 900);
        Assert.True(gen1Baseline.TargetDestroyed, $"Gen 1 baseline should intercept. {Describe(gen1Baseline)}");
        Assert.True(gen1Baseline.MinSweptCpaM <= ProximityRadiusM, $"Gen 1 baseline swept CPA should be under the warhead radius. {Describe(gen1Baseline)}");
        ClosedLoopFlight gen1Salvo = RunClosedLoopFlight(
            gen1Assets,
            afterburning: true,
            maxSteps: 900,
            flareKey: MtvFlareKey,
            flareCount: 4,
            flareTriggerRangeM: 1100.0,
            ejectionY: 15.0,
            releaseSpanS: 0.24);
        Assert.Equal(4, gen1Salvo.FlaresDispensed);
        Assert.True(gen1Salvo.FlareReleaseStep > 0);
        Assert.True(gen1Salvo.EverLocked && gen1Salvo.EverTone, $"Gen 1 should be tracking the target before the salvo. {Describe(gen1Salvo)}");
        Assert.False(gen1Salvo.TargetDestroyed, $"Gen 1 must be seduced by the MTV salvo and miss the target. {Describe(gen1Salvo)}");
        Assert.False(gen1Salvo.SawFuzeTriggered, $"Gen 1 seduced flight must not detonate on the target. {Describe(gen1Salvo)}");
        Assert.True(gen1Salvo.TargetAliveAtEnd && gen1Salvo.MissileAliveAtEnd, $"Gen 1 seduced flight should end with target and missile still alive. {Describe(gen1Salvo)}");
        Assert.True(gen1Salvo.MinSweptCpaM > 50.0, $"Gen 1 seduced flight should miss by tens of metres. {Describe(gen1Salvo)}");
        Assert.Equal(0, gen1Salvo.MaxCoastTriggerCount);
        Assert.False(gen1Salvo.FinalTone, $"Gen 1 should end without a usable tone after the flare capture. {Describe(gen1Salvo)}");

        // Gen 3: the very same four MTV flares are rejected by the two-colour ratio gate. The seeker
        // keeps toning/tracking the AB target unchanged (no IRCCM coast state) and still destroys it
        // with the same swept CPA as the no-flare baseline.
        SimDefSet gen3Assets = LoadClosedLoopAssets("gen3_two_color");
        ClosedLoopFlight gen3Baseline = RunClosedLoopFlight(gen3Assets, afterburning: true, maxSteps: 900);
        Assert.True(gen3Baseline.TargetDestroyed, $"Gen 3 baseline should intercept. {Describe(gen3Baseline)}");
        ClosedLoopFlight gen3Salvo = RunClosedLoopFlight(
            gen3Assets,
            afterburning: true,
            maxSteps: 900,
            flareKey: MtvFlareKey,
            flareCount: 4,
            flareTriggerRangeM: 1100.0,
            ejectionY: 15.0,
            releaseSpanS: 0.24);
        Assert.Equal(4, gen3Salvo.FlaresDispensed);
        Assert.True(gen3Salvo.FlareReleaseStep > 0);
        Assert.True(gen3Salvo.TargetDestroyed, $"Gen 3 must reject MTV and still destroy the target. {Describe(gen3Salvo)}");
        Assert.True(gen3Salvo.SawFuzeTriggered && gen3Salvo.SawEntityDestroyedTarget, $"Gen 3 MTV run must retain a clean proximity kill. {Describe(gen3Salvo)}");
        Assert.True(gen3Salvo.MinSweptCpaM <= ProximityRadiusM, $"Gen 3 MTV run swept CPA must stay under the warhead radius. {Describe(gen3Salvo)}");
        Assert.True(Math.Abs(gen3Salvo.MinSweptCpaM - gen3Baseline.MinSweptCpaM) <= 0.25, $"Gen 3 should fly essentially the baseline trajectory when MTV is rejected. baseline={Describe(gen3Baseline)} flare={Describe(gen3Salvo)}");
        Assert.True(gen3Salvo.MaxPrimitivesInField >= 7, $"Gen 3 should see the three aircraft primitives plus four flares in its scan FOV. {Describe(gen3Salvo)}");
        Assert.True(gen3Salvo.MaxSpectralRejectedPrimitives >= 4, $"Gen 3 must reject all four MTV flare primitives by the two-colour gate. {Describe(gen3Salvo)}");
        Assert.Equal(0, gen3Salvo.MaxCoastTriggerCount);
        Assert.True(gen3Salvo.EverLocked && gen3Salvo.EverTone, $"Gen 3 should keep a continuous tone through the rejected salvo. {Describe(gen3Salvo)}");
    }

    [Fact]
    public void SpectralMatchedFlareSeducesGen3TwoColorWhereMtvSalvoIsRejected()
    {
        // A non-afterburning target keeps the hot-nozzle tail signature (Gen 3 tracks it through the
        // two-colour gate). This makes the spectral discrimination unambiguous in closed loop: the
        // MTV salvo is rejected and harmless while the spectral-matched salvo (SWIR 65 / MWIR_Cont
        // 80 / MWIR_Plume 600 / LWIR 80 W/sr, two-colour ratio above the 1.5 gate) is admitted and
        // captures the seeker away from the target.
        SimDefSet assets = LoadClosedLoopAssets("gen3_two_color");
        ClosedLoopFlight baseline = RunClosedLoopFlight(assets, afterburning: false, maxSteps: 900);
        Assert.True(baseline.TargetDestroyed, $"Gen 3 MIL-tail baseline should intercept. {Describe(baseline)}");
        Assert.True(baseline.MinSweptCpaM <= ProximityRadiusM, $"Gen 3 MIL-tail baseline CPA should be inside the warhead radius. {Describe(baseline)}");

        ClosedLoopFlight mtv = RunClosedLoopFlight(
            assets,
            afterburning: false,
            maxSteps: 900,
            flareKey: MtvFlareKey,
            flareCount: 4,
            flareTriggerRangeM: 1100.0,
            ejectionY: 15.0,
            releaseSpanS: 0.24);
        Assert.Equal(4, mtv.FlaresDispensed);
        Assert.True(mtv.TargetDestroyed, $"Gen 3 MIL-tail run must reject MTV and still intercept. {Describe(mtv)}");
        Assert.True(mtv.MinSweptCpaM <= ProximityRadiusM, $"Gen 3 MIL-tail MTV run CPA must stay inside the warhead radius. {Describe(mtv)}");
        Assert.True(Math.Abs(mtv.MinSweptCpaM - baseline.MinSweptCpaM) <= 0.25, $"MTV rejection should leave the MIL-tail trajectory essentially unchanged. baseline={Describe(baseline)} flare={Describe(mtv)}");
        Assert.True(mtv.MaxPrimitivesInField >= 7, $"Gen 3 MIL-tail seeker should see three target primitives plus four MTV flares. {Describe(mtv)}");
        Assert.True(mtv.MaxSpectralRejectedPrimitives >= 4, $"All four MTV flares must be rejected by the two-colour gate. {Describe(mtv)}");
        Assert.Equal(0, mtv.MaxCoastTriggerCount);

        ClosedLoopFlight spectral = RunClosedLoopFlight(
            assets,
            afterburning: false,
            maxSteps: 900,
            flareKey: SpectralFlareKey,
            flareCount: 4,
            flareTriggerRangeM: 1100.0,
            ejectionY: 15.0,
            releaseSpanS: 0.24);
        Assert.Equal(4, spectral.FlaresDispensed);
        Assert.True(spectral.EverLocked && spectral.EverTone, $"Gen 3 should be tracking the MIL target before the spectral salvo. {Describe(spectral)}");
        Assert.False(spectral.TargetDestroyed, $"The admitted spectral-matched salvo must seduce Gen 3 away from the target. {Describe(spectral)}");
        Assert.False(spectral.SawFuzeTriggered, $"Seduced Gen 3 flight must not detonate on the target. {Describe(spectral)}");
        Assert.True(spectral.TargetAliveAtEnd && spectral.MissileAliveAtEnd, $"Seduced Gen 3 flight should end with target and missile alive. {Describe(spectral)}");
        Assert.True(spectral.MinSweptCpaM > 50.0, $"Spectral seduction should produce a large miss distance. {Describe(spectral)}");
        Assert.True(spectral.MaxPrimitivesInField >= 7, $"Gen 3 MIL-tail seeker should see three target primitives plus four spectral flares. {Describe(spectral)}");
        // The non-afterburning target's own SWIR-rich plume primitive is rejected by the two-colour
        // gate (the seeker tracks its hot nozzle); none of the four admitted spectral flares is
        // rejected, so at most that single target plume primitive is ever counted as rejected.
        Assert.True(spectral.MaxSpectralRejectedPrimitives <= 1, $"None of the spectral-matched flares should be rejected; only the MIL target plume may be. {Describe(spectral)}");
        Assert.True(spectral.MaxTrackVsTargetDeg > 1.0, $"The admitted flares should pull the seeker line of sight away from the target. {Describe(spectral)}");
        Assert.True(spectral.EverLost, $"The seduced seeker should eventually lose the target entirely. {Describe(spectral)}");
        Assert.False(spectral.FinalTone, $"Seduced Gen 3 seeker should end without a usable tone. {Describe(spectral)}");
    }

    [Fact]
    public void Gen2IrccmSurvivesMtvSalvoThatCapturesTheIrccmOffCounterfactual()
    {
        // Controlled IRCCM-off counterfactual: keep the same Gen 2 seeker, motor and geometry, but
        // raise the brightness-jump eta to 1e9 and the centroid-jump step to the 0.5 rad maximum so
        // neither kinematic IRCCM trigger can fire. The only difference between the two flights is
        // whether the two kinematic IRCCM triggers are active.
        const string irccmOffSeeker = "\n  irccm_brightness_jump_eta: 1000000000.0\n  irccm_centroid_step_rad: 0.5";
        SimDefSet onAssets = LoadClosedLoopAssets("gen2_rosette");
        SimDefSet offAssets = LoadClosedLoopAssets("gen2_rosette", extraSeekerYaml: irccmOffSeeker);

        ClosedLoopFlight baseline = RunClosedLoopFlight(onAssets, afterburning: false, maxSteps: 900);
        Assert.True(baseline.TargetDestroyed, $"Gen 2 MIL-tail baseline should intercept. {Describe(baseline)}");
        Assert.True(baseline.MinSweptCpaM <= ProximityRadiusM, $"Gen 2 MIL-tail baseline CPA should be inside the warhead radius. {Describe(baseline)}");

        // Four MTV flares ejected at 45 m/s lateral from a non-afterburning target when the missile
        // reaches 900 m. Measured on the frozen build: IRCCM-on destroys the target at ~3 m swept
        // CPA after coasting on the flare salvo; IRCCM-off never coasts and is pulled onto the flare
        // cluster, missing the target by ~79 m.
        ClosedLoopFlight on = RunClosedLoopFlight(
            onAssets,
            afterburning: false,
            maxSteps: 900,
            flareKey: MtvFlareKey,
            flareCount: 4,
            flareTriggerRangeM: 900.0,
            ejectionY: 45.0,
            releaseSpanS: 0.08);
        Assert.Equal(4, on.FlaresDispensed);
        Assert.True(on.FlareReleaseStep > 0);
        Assert.True(on.EverCoasting && on.MaxCoastTriggerCount >= 1, $"IRCCM-on must enter one or more kinematic coast states. {Describe(on)}");
        Assert.True(on.TargetDestroyed, $"IRCCM-on must survive the MTV salvo and destroy the target. {Describe(on)}");
        Assert.True(on.SawFuzeTriggered && on.SawEntityDestroyedTarget, $"IRCCM-on must retain a clean proximity kill. {Describe(on)}");
        Assert.True(on.MinSweptCpaM <= ProximityRadiusM, $"IRCCM-on swept CPA must stay inside the warhead radius. {Describe(on)}");

        ClosedLoopFlight off = RunClosedLoopFlight(
            offAssets,
            afterburning: false,
            maxSteps: 900,
            flareKey: MtvFlareKey,
            flareCount: 4,
            flareTriggerRangeM: 900.0,
            ejectionY: 45.0,
            releaseSpanS: 0.08);
        Assert.Equal(4, off.FlaresDispensed);
        Assert.True(off.EverLocked && off.EverTone, $"IRCCM-off control must acquire the target before the salvo. {Describe(off)}");
        Assert.Equal(0, off.MaxCoastTriggerCount);
        Assert.False(off.EverCoasting, $"IRCCM-off counterfactual must never enter a coast. {Describe(off)}");
        Assert.False(off.TargetDestroyed, $"IRCCM-off counterfactual must be captured by the same MTV salvo. {Describe(off)}");
        Assert.False(off.SawFuzeTriggered, $"Captured IRCCM-off flight must not detonate on the target. {Describe(off)}");
        Assert.True(off.TargetAliveAtEnd && off.MissileAliveAtEnd, $"Captured IRCCM-off flight should end with target and missile alive. {Describe(off)}");
        Assert.True(off.MinSweptCpaM > 30.0, $"IRCCM-off capture must produce a large miss distance. {Describe(off)}");
        Assert.True(off.MinSweptCpaM > on.MinSweptCpaM + 20.0, $"IRCCM must separate the on/off miss distances by a wide margin. {Describe(on)}");
    }

    [Fact]
    public void LoblFovOnlyHandoffInterceptsOnBoresightAndWithholdsGuidanceOutsideTheHandoffCone()
    {
        // Nominal on-boresight: the LoblFovOnly guidance law with the wide default handoff cone
        // (pi/3 rad) runs the same PN command as the omniscient baseline once the track is inside
        // the cone, and intercepts identically.
        SimDefSet baselineAssets = LoadClosedLoopAssets("gen3_two_color");
        SimDefSet nominalAssets = LoadClosedLoopAssets("gen3_two_color", handoffMode: "lobl_fov_only");
        ClosedLoopFlight baseline = RunClosedLoopFlight(baselineAssets, afterburning: true, maxSteps: 900);
        ClosedLoopFlight nominal = RunClosedLoopFlight(nominalAssets, afterburning: true, maxSteps: 900);
        Assert.True(baseline.TargetDestroyed, $"Omniscient baseline should intercept. {Describe(baseline)}");
        Assert.True(nominal.TargetDestroyed, $"On-boresight LoblFovOnly should intercept. {Describe(nominal)}");
        Assert.True(nominal.SawFuzeTriggered && nominal.SawEntityDestroyedTarget, $"On-boresight LoblFovOnly must retain a clean proximity kill. {Describe(nominal)}");
        Assert.True(nominal.MinSweptCpaM <= ProximityRadiusM, $"On-boresight LoblFovOnly swept CPA must be inside the warhead radius. {Describe(nominal)}");
        Assert.True(Math.Abs(nominal.MinSweptCpaM - baseline.MinSweptCpaM) <= 0.25, $"On-boresight LoblFovOnly CPA must be comparable to the baseline. baseline={Describe(baseline)} nominal={Describe(nominal)}");
        Assert.True(nominal.MaxAbsCmdRateRadps > 0.0, $"On-boresight LoblFovOnly inside the wide cone must command guidance. {Describe(nominal)}");

        // Off-boresight handoff-cone gate: target 1.5 deg off the missile body +X at launch
        // (y = 1500 m * tan(1.5 deg) = 39.27 m), inside the Gen 3 2.0 deg (0.035 rad) scan FOV but
        // outside an authored 0.017 rad (0.974 deg) LoblFovOnly handoff cone.
        const double offBoresightDeg = 1.5;
        double targetYOffsetM = ClosedLoopLaunchRangeM * Math.Tan(offBoresightDeg * Math.PI / 180.0);
        const double handoffConeRad = 0.017;
        double coneDeg = handoffConeRad * 180.0 / Math.PI;
        SimDefSet loblAssets = LoadClosedLoopAssets("gen3_two_color", handoffMode: "lobl_fov_only", handoffConeRad: handoffConeRad);
        ClosedLoopFlight lobl = RunClosedLoopFlight(loblAssets, afterburning: true, maxSteps: 900, targetYOffsetM: targetYOffsetM);
        Assert.True(lobl.FirstLockStep == 1 && lobl.EverLocked && lobl.EverTone, $"The off-boresight target is inside the seeker FOV and must tone. {Describe(lobl)}");
        Assert.True(lobl.FirstToneOffBoresightDeg > coneDeg && lobl.FirstToneOffBoresightDeg < 2.0, $"Target should start inside the 2.0 deg scan FOV but outside the {coneDeg:F3} deg handoff cone; got {lobl.FirstToneOffBoresightDeg:F3} deg. {Describe(lobl)}");
        Assert.Equal(0.0, lobl.MaxAbsCmdRateRadps);
        Assert.False(lobl.EverHobsLatched, $"LoblFovOnly must never latch the omniscient handoff. {Describe(lobl)}");
        Assert.True(lobl.MaxAbsMissileVelocityY < 1.0e-3, $"With guidance withheld the missile must not turn toward the off-boresight target; max |Vy|={lobl.MaxAbsMissileVelocityY:E3} m/s. {Describe(lobl)}");
        Assert.True(lobl.LastToneOffBoresightDeg > 20.0, $"The seeker gimbal should keep toning on the target while it sweeps far outside the handoff cone; last toned off-boresight={lobl.LastToneOffBoresightDeg:F2} deg. {Describe(lobl)}");
        Assert.True(lobl.EverLost, $"The straight-flying missile should eventually leave the seeker gimbal envelope. {Describe(lobl)}");
        Assert.False(lobl.TargetDestroyed, $"LoblFovOnly outside its handoff cone must withhold guidance and miss. {Describe(lobl)}");
        Assert.False(lobl.SawFuzeTriggered, $"Guidance-withheld LoblFovOnly flight must not detonate on the target. {Describe(lobl)}");
        Assert.True(lobl.TargetAliveAtEnd && lobl.MissileAliveAtEnd, $"Guidance-withheld flight should end with target and missile alive. {Describe(lobl)}");
        Assert.True(lobl.MinSweptCpaM > 200.0, $"Guidance-withheld missile should pass hundreds of metres from the target. {Describe(lobl)}");

        // Positive control: OmniscientHobs with the SAME 0.017 rad cone. Initially outside the cone,
        // it executes pre-handoff turn-in toward the tone, latches inside the cone, then guides to a
        // proximity kill.
        SimDefSet hobsAssets = LoadClosedLoopAssets("gen3_two_color", handoffMode: "omniscient_hobs", handoffConeRad: handoffConeRad);
        ClosedLoopFlight hobs = RunClosedLoopFlight(hobsAssets, afterburning: true, maxSteps: 900, targetYOffsetM: targetYOffsetM);
        Assert.True(hobs.EverHobsLatched, $"OmniscientHobs control should turn in and latch inside the same handoff cone. {Describe(hobs)}");
        Assert.True(hobs.FirstHobsLatchStep > 1 && hobs.FirstHobsLatchStep <= 40, $"Expected turn-in to latch within the first 40 ticks; latched at {hobs.FirstHobsLatchStep}. {Describe(hobs)}");
        Assert.True(hobs.MaxAbsCmdRateRadps > 0.05, $"OmniscientHobs control must command meaningful steering. {Describe(hobs)}");
        Assert.True(hobs.MaxAbsMissileVelocityY > 1.0, $"OmniscientHobs control should turn toward the off-boresight target; max |Vy|={hobs.MaxAbsMissileVelocityY:F3} m/s. {Describe(hobs)}");
        Assert.True(hobs.TargetDestroyed, $"OmniscientHobs control with the same cone must destroy the target. {Describe(hobs)}");
        Assert.True(hobs.SawFuzeTriggered && hobs.SawEntityDestroyedTarget, $"OmniscientHobs control must retain a clean proximity kill. {Describe(hobs)}");
        Assert.True(hobs.MinSweptCpaM <= ProximityRadiusM, $"OmniscientHobs control swept CPA must be inside the warhead radius. {Describe(hobs)}");
    }

    [Fact]
    public void CloneSnapshotAndStateHashKeepActiveGuidedEoIrStateInLockstep()
    {
        // Live guided Gen 2 flight against a non-afterburning target with four MTV flares burning
        // and the seeker actively tracking/coasting. CloneForScratch and snapshot-restore are taken
        // mid-salvo with non-default EO/IR sun and cloud settings, then all three worlds are stepped
        // through the coast/flare-burn phase and compared for bit-exact world hash and EO/IR state.
        SimDefSet assets = LoadClosedLoopAssets("gen2_rosette");
        SimWorld source = CreateClosedLoopWorld(assets, afterburning: false, ClosedLoopLaunchRangeM, out EntityHandle target, out EntityHandle missile);
        var flares = new List<EntityHandle>();
        int releaseStep = -1;
        for (int step = 0; step < 400; step++)
        {
            if (releaseStep < 0 &&
                source.Entities.IsAlive(target) && source.Entities.IsAlive(missile) &&
                source.TryGetAirframeState(target, out FlightState targetBefore, out _) &&
                source.TryGetOrdnanceState(missile, out OrdnanceState missileBefore, out _) &&
                DistanceM(missileBefore.PositionM, targetBefore.PositionM) <= 900.0)
            {
                int spawned = source.DispenseFlare(
                    assets,
                    MtvFlareKey,
                    "air.simdef",
                    target,
                    out _,
                    flareCount: 4,
                    releaseSpanS: 0.08,
                    ejectionVelocityBodyMps: new Vec3d(0.0, 45.0, 0.0));
                Assert.Equal(4, spawned);
                releaseStep = step;
                var releaseEvents = new CausalEvent[32];
                int eventCount = source.Events.Drain(releaseEvents);
                for (int e = 0; e < eventCount; e++)
                {
                    if (releaseEvents[e].Code == EventCode.FlareDeployed && releaseEvents[e].Subject == target)
                    {
                        flares.Add(releaseEvents[e].Target);
                    }
                }

                Assert.Equal(4, flares.Count);
            }

            SimWorld.AdvanceSteps(ref source, default, 1, Dt);
            if (releaseStep >= 0 && step >= releaseStep + 12)
            {
                break;
            }
        }

        Assert.True(releaseStep > 0, "The flare salvo was never released during setup.");
        Assert.True(source.TryGetIrSeekerState(missile, out IrSeekerState snapshotState, out IrSeekerDiagnostics snapshotDiagnostics));
        Assert.True(snapshotDiagnostics.Tone, $"Snapshot must be taken while the seeker is actively toning. state={snapshotState.Phase}, tone={snapshotDiagnostics.Tone}, prim={snapshotDiagnostics.PrimitivesInField}, coast={snapshotDiagnostics.IrccmCoasting}.");
        Assert.True(snapshotState.Phase is IrSeekerPhase.Locked or IrSeekerPhase.Coasting, $"Snapshot seeker phase should be Locked or Coasting, got {snapshotState.Phase}.");
        Assert.True(snapshotState.TickCount > 0 && snapshotState.SimTimeS > 0.0);
        int activeFlaresAtSnapshot = 0;
        var snapshotFlareStates = new Dictionary<EntityHandle, BallisticState>();
        foreach (EntityHandle flare in flares)
        {
            Assert.True(source.TryGetBallisticState(flare, out BallisticState snapshotFlare), "Release event must reference a live flare entity.");
            snapshotFlareStates[flare] = snapshotFlare;
            if (snapshotFlare.Active && snapshotFlare.FlightTimeS > 0.0)
            {
                activeFlaresAtSnapshot++;
            }
        }

        Assert.Equal(4, activeFlaresAtSnapshot);

        // Non-default EO/IR environment carried through CopyTo and the snapshot: a remote cloud
        // volume clear of the engagement geometry and a below-horizon sun direction.
        var clouds = new CloudVolumeField(2);
        _ = clouds.Add(new Vec3d(7000.0, -500.0, 3000.0), new Vec3d(8000.0, 500.0, 4000.0), 5.0e-4);
        source.SetEoIrCloudField(clouds);
        source.SetEoIrSunDirectionWorld(new Vec3d(0.0, 0.0, -1.0));

        byte[] hashBefore = WorldHash(source);
        SimWorld clone = SimWorld.CreateMultiBody(Dt, 0UL, 24, 256, assets.ConfigSetHash);
        SimWorld.CloneForScratch(in source, ref clone);
        SimSnapshot snapshot = SimWorld.CaptureSnapshot(in source);
        SimWorld restored = SimWorld.CreateMultiBody(Dt, 0UL, 24, 256, assets.ConfigSetHash);
        Assert.True(SimWorld.TryRestoreSnapshot(in snapshot, ref restored), "Snapshot restore must succeed.");

        Assert.Equal(hashBefore, WorldHash(clone));
        Assert.Equal(hashBefore, WorldHash(restored));
        AssertActiveEoIrParity(source, clone, missile, target, flares, "clone immediately after CopyTo");
        AssertActiveEoIrParity(source, restored, missile, target, flares, "snapshot restore before stepping");

        // Step the original, CloneForScratch copy and restored snapshot in lockstep through 0.75 s
        // of active flare burn / seeker coast / closure.
        const int ParitySteps = 90;
        SimWorld.AdvanceSteps(ref source, default, ParitySteps, Dt);
        SimWorld.AdvanceSteps(ref clone, default, ParitySteps, Dt);
        SimWorld.AdvanceSteps(ref restored, default, ParitySteps, Dt);

        byte[] hashSource = WorldHash(source);
        byte[] hashClone = WorldHash(clone);
        byte[] hashRestored = WorldHash(restored);
        Assert.NotEqual(hashBefore, hashSource);
        Assert.Equal(hashSource, hashClone);
        Assert.Equal(hashSource, hashRestored);
        AssertActiveEoIrParity(source, clone, missile, target, flares, "clone after 90 lockstep ticks");
        AssertActiveEoIrParity(source, restored, missile, target, flares, "snapshot restore after 90 lockstep ticks");

        // Prove the compared EO/IR state actually advanced: seeker tick counter moved, the flare
        // flight clock advanced, and each flare is still a live burning emitter in the scene.
        Assert.True(source.TryGetIrSeekerState(missile, out IrSeekerState finalState, out IrSeekerDiagnostics finalDiagnostics));
        Assert.True(finalState.TickCount > snapshotState.TickCount, "Seeker state must have advanced during the parity window.");
        Assert.True(finalState.SimTimeS > snapshotState.SimTimeS);
        Assert.True(finalState.Phase is IrSeekerPhase.Locked or IrSeekerPhase.Coasting or IrSeekerPhase.Lost);
        foreach (EntityHandle flare in flares)
        {
            Assert.True(source.TryGetBallisticState(flare, out BallisticState finalFlare));
            Assert.True(snapshotFlareStates.TryGetValue(flare, out BallisticState snapshotFlare));
            Assert.True(finalFlare.FlightTimeS > snapshotFlare.FlightTimeS + 0.7, $"Flare flight clock should advance by ~0.75 s; before={snapshotFlare.FlightTimeS:F3}, after={finalFlare.FlightTimeS:F3}.");
            Assert.True(finalFlare.Active && finalFlare.Intensity > 0.0, "Flares should still be burning at the end of the parity window.");
        }
    }

    private static string BuildIrMissileYaml(string kind, bool motor = false) => $"""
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
        {(motor ? MotorYaml() : string.Empty)}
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

    // ------------------------------------------------------------------ closed-loop fixtures/helpers

    private const double ProximityRadiusM = 12.0;
    private const double ClosedLoopLaunchRangeM = 1500.0;
    private const double ClosedLoopTargetSpeedMps = 220.0;
    private const double ClosedLoopTargetThrottle = 0.85;
    private const double ClosedLoopAltitudeM = 5000.0;
    private const double ClosedLoopMissileSpeedMps = 300.0;
    private const ulong ClosedLoopSeed = 1234UL;
    private const string MtvFlareKey = "mtv.simdef";
    private const string SpectralFlareKey = "spectral.simdef";
    private const double WideHandoffConeRad = 1.0471975511965976;

    private sealed class ClosedLoopFlight
    {
        public bool TargetDestroyed;
        public bool MissileAliveAtEnd;
        public bool TargetAliveAtEnd;
        public bool SawFuzeTriggered;
        public bool SawEntityDestroyedTarget;
        public bool SawDirectImpact;
        public bool SawSweptCpaReason;
        public int Steps;
        public int FlaresDispensed;
        public int FlareReleaseStep = -1;
        public int FirstLockStep = -1;
        public int FirstLostStep = -1;
        public bool EverTone;
        public bool EverLocked;
        public bool EverLost;
        public bool EverCoasting;
        public int MaxCoastTriggerCount;
        public int MaxSpectralRejectedPrimitives;
        public int MaxPrimitivesInField;
        public double MinDistanceM = double.PositiveInfinity;
        public double MinSweptCpaM = double.PositiveInfinity;
        public double MaxTrackVsTargetDeg;
        public double FirstToneOffBoresightDeg = double.NaN;
        public double LastToneOffBoresightDeg = double.NaN;
        public double MaxAbsCmdRateRadps;
        public double MaxAbsMissileVelocityY;
        public bool EverHobsLatched;
        public int FirstHobsLatchStep = -1;
        public double FinalMissileYM;
        public IrSeekerPhase FinalPhase;
        public bool FinalTone;
    }

    private static string MotorYaml() => """
        motor:
          stages:
            - delay_s: 0.0
              burn_time_s: 4.0
              propellant_mass_kg: 27.0
              sea_level_thrust_n: 12000.0
              vacuum_thrust_n: 13500.0
        """;

    private static string BuildTargetThermalAirframeYaml(bool afterburner)
    {
        string synthetic = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "synthetic-airframe.yaml"));
        return synthetic + "\n" + $"""
            thermal_source:
              profile: default_aircraft
              afterburner_on: {(afterburner ? "true" : "false")}
            """;
    }

    private static string BuildThermalFlareYaml(double swirPeakWsr, double mwirContPeakWsr, double mwirPlumePeakWsr, double lwirPeakWsr)
    {
        var inv = CultureInfo.InvariantCulture;
        return $"""
            role: ballistic
            kind: flare
            mass_kg: 0.25
            caliber_m: 0.05
            dispersion_rad: 0.01
            cd_curve:
              - [0.0, 0.6]
              - [1.0, 0.7]
              - [3.0, 0.9]
            decoy:
              bloom_time_s: 0.2
              bloom_area_multiplier: 4.0
              burn_time_s: 4.5
              peak_intensity: 1.0
            flare_thermal:
              rise_time_s: 0.08
              burn_time_s: 4.5
              min_mass_fraction: 0.35
              thruster_force_n: 80.0
              thruster_burn_s: 0.8
              uvc_peak_wsr: 0
              near_uv_peak_wsr: 0
              swir_peak_wsr: {swirPeakWsr.ToString("R", inv)}
              mwir_cont_peak_wsr: {mwirContPeakWsr.ToString("R", inv)}
              mwir_plume_peak_wsr: {mwirPlumePeakWsr.ToString("R", inv)}
              lwir_peak_wsr: {lwirPeakWsr.ToString("R", inv)}
            """;
    }

    private static string BuildClosedLoopMissileYaml(
        string kind,
        string? handoffMode = null,
        double handoffConeRad = WideHandoffConeRad,
        string? extraGuidanceYaml = null,
        string? extraSeekerYaml = null)
    {
        var inv = CultureInfo.InvariantCulture;
        string handoff = handoffMode is null ? string.Empty : $"\n  handoff_mode: {handoffMode}";
        string extraGuidance = extraGuidanceYaml is null ? string.Empty : "\n" + extraGuidanceYaml;
        string extraSeeker = extraSeekerYaml is null ? string.Empty : "\n" + extraSeekerYaml.TrimStart('\n');
        return $"""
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
            {MotorYaml()}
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
              handoff_cone_rad: {handoffConeRad.ToString("R", inv)}{handoff}
              rate_kp: 12.0
              aoa_kp: 5.0
              guidance_computer: analog_rate_loop
              closing_speed_source: nominal_constant
              nominal_closing_speed_mps: 800.0
              nav_sensors: [roll_rate_damper]{extraGuidance}
            ir_seeker:
              kind: {kind}{extraSeeker}
            """;
    }

    private static SimDefSet LoadClosedLoopAssets(
        string kind,
        string? handoffMode = null,
        double handoffConeRad = WideHandoffConeRad,
        string? extraGuidanceYaml = null,
        string? extraSeekerYaml = null)
    {
        string airYaml = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "air.yaml"));
        return SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>>
        {
            ["air.simdef"] = ConfigBaker.Bake(airYaml),
            ["airframe_ab.simdef"] = ConfigBaker.Bake(BuildTargetThermalAirframeYaml(afterburner: true)),
            ["airframe_mil.simdef"] = ConfigBaker.Bake(BuildTargetThermalAirframeYaml(afterburner: false)),
            ["missile.simdef"] = ConfigBaker.Bake(BuildClosedLoopMissileYaml(kind, handoffMode, handoffConeRad, extraGuidanceYaml, extraSeekerYaml)),
            // Calibrated MTV fixture (SWIR 400 / MWIR_Cont 246 / MWIR_Plume 0 / LWIR 100 W/sr) and the
            // spectral-matched fixture (SWIR 65 / MWIR_Cont 80 / MWIR_Plume 600 / LWIR 80 W/sr).
            [MtvFlareKey] = ConfigBaker.Bake(BuildThermalFlareYaml(400.0, 246.0, 0.0, 100.0)),
            [SpectralFlareKey] = ConfigBaker.Bake(BuildThermalFlareYaml(65.0, 80.0, 600.0, 80.0)),
        });
    }

    private static SimWorld CreateClosedLoopWorld(
        SimDefSet assets,
        bool afterburning,
        double launchRangeM,
        out EntityHandle target,
        out EntityHandle missile,
        double targetYOffsetM = 0.0,
        bool hasWarhead = true,
        ulong seed = ClosedLoopSeed)
    {
        SimWorld world = SimWorld.CreateMultiBody(Dt, seed, 24, 256, assets.ConfigSetHash);
        var targetState = new FlightState(
            new Vec3d(launchRangeM, targetYOffsetM, ClosedLoopAltitudeM),
            new Vec3d(ClosedLoopTargetSpeedMps, 0.0, 0.0),
            new Quatd(0.0, 0.0, 0.0, 1.0),
            default);
        target = world.SpawnAirframe(assets, afterburning ? "airframe_ab.simdef" : "airframe_mil.simdef", "air.simdef", null, in targetState);
        world.SetAirframeInput(target, new PlayerInput { ThrottleLin = ClosedLoopTargetThrottle });
        var missileState = new OrdnanceState(
            new Vec3d(0.0, 0.0, ClosedLoopAltitudeM),
            new Vec3d(ClosedLoopMissileSpeedMps, 0.0, 0.0),
            new Quatd(0.0, 0.0, 0.0, 1.0),
            default,
            0.0);
        var warhead = new WarheadParameters(0.2, ProximityRadiusM, 0.7, 5.0, 100.0, 2.0);
        missile = world.SpawnOrdnance(assets, "missile.simdef", "air.simdef", in missileState, warhead: in warhead, hasWarhead: hasWarhead, faction: 1);
        return world;
    }

    private static ClosedLoopFlight RunClosedLoopFlight(
        SimDefSet assets,
        bool afterburning,
        double launchRangeM = ClosedLoopLaunchRangeM,
        int maxSteps = 900,
        bool hasWarhead = true,
        string? flareKey = null,
        int flareCount = 0,
        double flareTriggerRangeM = 0.0,
        double ejectionY = 0.0,
        double ejectionZ = 0.0,
        double releaseSpanS = 0.08,
        double targetYOffsetM = 0.0)
    {
        var result = new ClosedLoopFlight();
        SimWorld world = CreateClosedLoopWorld(assets, afterburning, launchRangeM, out EntityHandle target, out EntityHandle missile, targetYOffsetM, hasWarhead);
        for (int step = 0; step < maxSteps; step++)
        {
            OrdnanceState prevMissile = default;
            FlightState prevTarget = default;
            bool havePrevPair = world.Entities.IsAlive(missile) && world.Entities.IsAlive(target) &&
                world.TryGetOrdnanceState(missile, out prevMissile, out _) &&
                world.TryGetAirframeState(target, out prevTarget, out _);
            Vec3d prevRel = havePrevPair ? Relative(prevMissile.PositionM, prevTarget.PositionM) : default;
            if (flareKey is not null && flareCount > 0 && result.FlareReleaseStep < 0 && havePrevPair &&
                DistanceM(prevMissile.PositionM, prevTarget.PositionM) <= flareTriggerRangeM)
            {
                int spawned = world.DispenseFlare(
                    assets,
                    flareKey,
                    "air.simdef",
                    target,
                    out _,
                    flareCount: flareCount,
                    releaseSpanS: releaseSpanS,
                    ejectionVelocityBodyMps: new Vec3d(0.0, ejectionY, ejectionZ));
                result.FlaresDispensed += spawned;
                result.FlareReleaseStep = step;
                var releaseEvents = new CausalEvent[16];
                _ = world.Events.Drain(releaseEvents);
            }

            SimWorld.AdvanceSteps(ref world, default, 1, Dt);
            result.Steps = step + 1;
            bool haveMissileState = world.TryGetOrdnanceState(missile, out OrdnanceState missileState, out OrdnanceGuidanceState guidanceState);
            bool haveTargetState = world.TryGetAirframeState(target, out FlightState targetState, out SubsystemKills targetKills);
            if (haveTargetState && (targetKills & SubsystemKills.AirframeDestroyed) != 0)
            {
                result.TargetDestroyed = true;
            }

            if (haveMissileState)
            {
                result.MaxAbsCmdRateRadps = Math.Max(result.MaxAbsCmdRateRadps, Math.Max(Math.Abs(guidanceState.CmdRatePitchRadps), Math.Abs(guidanceState.CmdRateYawRadps)));
                result.MaxAbsMissileVelocityY = Math.Max(result.MaxAbsMissileVelocityY, Math.Abs(missileState.VelocityMps.Y));
                result.FinalMissileYM = missileState.PositionM.Y;
                if (guidanceState.HobsLatched)
                {
                    result.EverHobsLatched = true;
                    if (result.FirstHobsLatchStep < 0)
                    {
                        result.FirstHobsLatchStep = result.Steps;
                    }
                }
            }

            bool haveSeeker = world.TryGetIrSeekerState(missile, out IrSeekerState seekerState, out IrSeekerDiagnostics seekerDiag);
            if (haveSeeker)
            {
                result.FinalPhase = seekerState.Phase;
                result.FinalTone = seekerDiag.Tone;
                result.EverTone |= seekerDiag.Tone;
                result.EverLocked |= seekerState.Phase == IrSeekerPhase.Locked;
                result.EverLost |= seekerState.Phase == IrSeekerPhase.Lost;
                if (seekerState.Phase == IrSeekerPhase.Locked && result.FirstLockStep < 0)
                {
                    result.FirstLockStep = result.Steps;
                }

                if (seekerState.Phase == IrSeekerPhase.Lost && result.FirstLostStep < 0)
                {
                    result.FirstLostStep = result.Steps;
                }

                result.EverCoasting |= seekerDiag.IrccmCoasting || seekerState.Phase == IrSeekerPhase.Coasting;
                result.MaxCoastTriggerCount = Math.Max(result.MaxCoastTriggerCount, checked((int)seekerState.CoastTriggerCount));
                result.MaxSpectralRejectedPrimitives = Math.Max(result.MaxSpectralRejectedPrimitives, seekerDiag.SpectralRejectedPrimitives);
                result.MaxPrimitivesInField = Math.Max(result.MaxPrimitivesInField, seekerDiag.PrimitivesInField);
            }

            if (haveMissileState && haveTargetState)
            {
                double distance = DistanceM(missileState.PositionM, targetState.PositionM);
                if (distance < result.MinDistanceM)
                {
                    result.MinDistanceM = distance;
                }

                if (havePrevPair)
                {
                    Vec3d relNow = Relative(missileState.PositionM, targetState.PositionM);
                    double swept = SweptSegmentDistanceM(prevRel, relNow);
                    if (swept < result.MinSweptCpaM)
                    {
                        result.MinSweptCpaM = swept;
                    }
                }

                if (haveSeeker && distance > 1e-9)
                {
                    Vec3d toTarget = Relative(targetState.PositionM, missileState.PositionM);
                    if (seekerDiag.Tone)
                    {
                        double trackErrorDeg = AngleRad(seekerState.LosDirWorld, toTarget) * 180.0 / Math.PI;
                        if (trackErrorDeg > result.MaxTrackVsTargetDeg)
                        {
                            result.MaxTrackVsTargetDeg = trackErrorDeg;
                        }

                        double offBoresightDeg = AngleRad(FrameRotation.Rotate(missileState.BodyToWorld, new Vec3d(1.0, 0.0, 0.0)), toTarget) * 180.0 / Math.PI;
                        if (double.IsNaN(result.FirstToneOffBoresightDeg))
                        {
                            result.FirstToneOffBoresightDeg = offBoresightDeg;
                        }

                        result.LastToneOffBoresightDeg = offBoresightDeg;
                    }
                }
            }

            if (result.TargetDestroyed || !world.Entities.IsAlive(missile) || !world.Entities.IsAlive(target))
            {
                break;
            }
        }

        result.MissileAliveAtEnd = world.Entities.IsAlive(missile);
        result.TargetAliveAtEnd = world.Entities.IsAlive(target);
        var events = new CausalEvent[512];
        int eventCount = world.Events.Drain(events);
        for (int e = 0; e < eventCount; e++)
        {
            CausalEvent evt = events[e];
            if (evt.Target != target)
            {
                continue;
            }

            if (evt.Code == EventCode.FuzeTriggered)
            {
                result.SawFuzeTriggered = true;
                result.SawDirectImpact |= evt.Reason == ReasonCode.DirectImpact;
                result.SawSweptCpaReason |= evt.Reason == ReasonCode.SweptCpa;
            }
            else if (evt.Code == EventCode.EntityDestroyed)
            {
                result.SawEntityDestroyedTarget = true;
            }
        }

        return result;
    }

    private static void AssertActiveEoIrParity(
        SimWorld source,
        SimWorld other,
        EntityHandle missile,
        EntityHandle target,
        List<EntityHandle> flares,
        string label)
    {
        Assert.True(source.TryGetIrSeekerState(missile, out IrSeekerState sourceSeeker, out IrSeekerDiagnostics sourceDiag), label + ": source IR seeker state missing.");
        Assert.True(other.TryGetIrSeekerState(missile, out IrSeekerState otherSeeker, out IrSeekerDiagnostics otherDiag), label + ": copy IR seeker state missing.");
        Assert.Equal(sourceSeeker, otherSeeker);
        Assert.Equal(sourceDiag, otherDiag);
        Assert.Equal(source.GetOrdnanceTrackForTest(missile), other.GetOrdnanceTrackForTest(missile));
        Assert.True(source.TryGetOrdnanceState(missile, out OrdnanceState sourceOrdnance, out OrdnanceGuidanceState sourceGuidance), label + ": source ordnance state missing.");
        Assert.True(other.TryGetOrdnanceState(missile, out OrdnanceState otherOrdnance, out OrdnanceGuidanceState otherGuidance), label + ": copy ordnance state missing.");
        Assert.Equal(sourceOrdnance, otherOrdnance);
        Assert.Equal(sourceGuidance, otherGuidance);
        Assert.True(source.TryGetAirframeState(target, out FlightState sourceTarget, out SubsystemKills sourceKills), label + ": source airframe state missing.");
        Assert.True(other.TryGetAirframeState(target, out FlightState otherTarget, out SubsystemKills otherKills), label + ": copy airframe state missing.");
        Assert.Equal(sourceTarget, otherTarget);
        Assert.Equal(sourceKills, otherKills);
        foreach (EntityHandle flare in flares)
        {
            Assert.True(source.TryGetBallisticState(flare, out BallisticState sourceFlare), label + ": source flare state missing.");
            Assert.True(other.TryGetBallisticState(flare, out BallisticState otherFlare), label + ": copy flare state missing.");
            Assert.Equal(sourceFlare, otherFlare);
        }
    }

    private static byte[] WorldHash(SimWorld world)
    {
        byte[] hash = new byte[32];
        SimWorld.ComputeStateHash(in world, hash);
        return hash;
    }

    private static string Describe(ClosedLoopFlight f) => FormattableString.Invariant(
        $"steps={f.Steps}, destroyed={f.TargetDestroyed}, fuze={f.SawFuzeTriggered}, sweptReason={f.SawSweptCpaReason}, impactReason={f.SawDirectImpact}, destroyedEvent={f.SawEntityDestroyedTarget}, missileAlive={f.MissileAliveAtEnd}, targetAlive={f.TargetAliveAtEnd}, minDist={f.MinDistanceM:F2} m, sweptCpa={f.MinSweptCpaM:F2} m, firstLock={f.FirstLockStep}, firstLost={f.FirstLostStep}, everTone={f.EverTone}, everCoasting={f.EverCoasting}, maxCoastTriggers={f.MaxCoastTriggerCount}, maxRejected={f.MaxSpectralRejectedPrimitives}, maxPrims={f.MaxPrimitivesInField}, maxTrackVsTarget={f.MaxTrackVsTargetDeg:F2} deg, firstToneOffBore={f.FirstToneOffBoresightDeg:F3} deg, lastToneOffBore={f.LastToneOffBoresightDeg:F2} deg, maxCmdRate={f.MaxAbsCmdRateRadps:F4}, maxAbsVy={f.MaxAbsMissileVelocityY:F4}, hobsLatched={f.EverHobsLatched} at {f.FirstHobsLatchStep}, finalPhase={f.FinalPhase}, finalTone={f.FinalTone}, finalMissileY={f.FinalMissileYM:F3} m, flares={f.FlaresDispensed} released at step {f.FlareReleaseStep}");

    private static Vec3d Relative(Vec3d a, Vec3d b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);

    private static double DistanceM(Vec3d a, Vec3d b)
    {
        Vec3d d = Relative(a, b);
        return Math.Sqrt((d.X * d.X) + (d.Y * d.Y) + (d.Z * d.Z));
    }

    /// <summary>Exact minimum distance from the origin to the linear swept relative segment a -> b.</summary>
    private static double SweptSegmentDistanceM(Vec3d a, Vec3d b)
    {
        Vec3d segment = Relative(b, a);
        double lengthSq = (segment.X * segment.X) + (segment.Y * segment.Y) + (segment.Z * segment.Z);
        double s = lengthSq > 1e-18 ? Math.Clamp(-((a.X * segment.X) + (a.Y * segment.Y) + (a.Z * segment.Z)) / lengthSq, 0.0, 1.0) : 0.0;
        return DistanceM(new Vec3d(a.X + (segment.X * s), a.Y + (segment.Y * s), a.Z + (segment.Z * s)), default);
    }

    private static double AngleRad(Vec3d a, Vec3d b)
    {
        double la = Math.Sqrt((a.X * a.X) + (a.Y * a.Y) + (a.Z * a.Z));
        double lb = Math.Sqrt((b.X * b.X) + (b.Y * b.Y) + (b.Z * b.Z));
        if (!(la > 1e-12) || !(lb > 1e-12))
        {
            return 0.0;
        }

        return Math.Acos(Math.Clamp(((a.X * b.X) + (a.Y * b.Y) + (a.Z * b.Z)) / (la * lb), -1.0, 1.0));
    }

    /// <summary>Removes a trailing optional section from a baked pack and repairs the pack header.</summary>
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
