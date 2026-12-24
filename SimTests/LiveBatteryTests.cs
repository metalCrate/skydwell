using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using SimCli;
using SimCore;
using SimCore.Contracts;
using Xunit;

namespace SimTests;

public sealed class LiveBatteryTests
{
    private const double Dt = 1.0 / 120.0;
    private static readonly string[] PackFiles = ["air.simdef", "ord.simdef"];

    [Fact]
    public void BatteryLifetimeBakesRoundTripsAndOmitsTheLegacyDefault()
    {
        byte[] legacyPack = ConfigBaker.Bake(BuildOrdnanceYaml());
        byte[] infinitePack = ConfigBaker.Bake(BuildOrdnanceYaml("max_battery_s: Infinity"));
        byte[] plusInfinitePack = ConfigBaker.Bake(BuildOrdnanceYaml("max_battery_s: +Infinity"));
        byte[] finitePack = ConfigBaker.Bake(BuildOrdnanceYaml("max_battery_s: 45.0"));

        Assert.Equal(legacyPack, infinitePack);
        Assert.Equal(legacyPack, plusInfinitePack);
        Assert.NotEqual(legacyPack, finitePack);
        Assert.Equal(-1, FindSectionPayloadOffset(legacyPack, 31));
        Assert.Equal(-1, FindSectionPayloadOffset(infinitePack, 31));

        int payload = FindSectionPayloadOffset(finitePack, 31);
        Assert.True(payload >= 0);
        Assert.Equal(45.0, BinaryPrimitives.ReadDoubleLittleEndian(finitePack.AsSpan(payload, sizeof(double))));

        SimDefSet infinite = LoadAssets("max_battery_s: Infinity");
        SimDefSet finite = LoadAssets("max_battery_s: 45.0");
        Assert.True(double.IsPositiveInfinity(infinite.Ordnances["ord.simdef"].MaxBatteryS));
        Assert.Equal(45.0, finite.Ordnances["ord.simdef"].MaxBatteryS);
    }

    [Fact]
    public void OrdnanceConstructorValidatesBatteryLifetime()
    {
        OrdnanceDragPoint[] drag = [new(0.0, 0.2), new(1.0, 0.2)];
        OrdnanceMotorStage[] stages = [new(0.0, 1.0, 1.0, 100.0, 200.0)];
        var finite = new OrdnanceDefinition(
            10.0, 0.1, 1.0, 0.01, 1.0, 1.0, 0.1, new Vec3d(0.1, 0.1, 0.1),
            drag, stages, maxBatteryS: 12.5);
        var unlimited = new OrdnanceDefinition(
            10.0, 0.1, 1.0, 0.01, 1.0, 1.0, 0.1, new Vec3d(0.1, 0.1, 0.1),
            drag, stages);
        Assert.Equal(12.5, finite.MaxBatteryS);
        Assert.True(double.IsPositiveInfinity(unlimited.MaxBatteryS));

        foreach (double invalid in new[] { 0.0, -1.0, double.NaN, double.NegativeInfinity })
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => new OrdnanceDefinition(
                10.0, 0.1, 1.0, 0.01, 1.0, 1.0, 0.1, new Vec3d(0.1, 0.1, 0.1),
                drag, stages, maxBatteryS: invalid));
        }
    }

    [Theory]
    [InlineData("0.0")]
    [InlineData("-1.0")]
    [InlineData("NaN")]
    [InlineData("-Infinity")]
    [InlineData("1e400")]
    [InlineData("-1e400")]
    [InlineData("1e309")]
    [InlineData("not-a-number")]
    public void BatteryLifetimeRejectsNonPositiveAndNonNumericValues(string value)
    {
        string yaml = BuildOrdnanceYaml($"max_battery_s: {value}");
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(yaml));
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(-1.0)]
    [InlineData(double.NaN)]
    [InlineData(double.NegativeInfinity)]
    [InlineData(double.PositiveInfinity)]
    public void BatteryLifetimeLoaderRejectsInvalidSectionPayload(double value)
    {
        byte[] pack = ConfigBaker.Bake(BuildOrdnanceYaml("max_battery_s: 45.0"));
        int payload = FindSectionPayloadOffset(pack, 31);
        Assert.True(payload >= 0);
        BinaryPrimitives.WriteDoubleLittleEndian(pack.AsSpan(payload, sizeof(double)), value);

        Assert.Throws<InvalidDataException>(() => SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>>
        {
            ["ord.simdef"] = pack,
        }));
    }

    [Fact]
    public void BatterySectionRejectsWrongRoleHeaderFieldsAndLength()
    {
        byte[] airPack = ConfigBaker.Bake(File.ReadAllText(
            Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "air.yaml")));
        byte[] ordnancePack = ConfigBaker.Bake(BuildOrdnanceYaml());
        byte[] payload = new byte[sizeof(double)];
        BinaryPrimitives.WriteDoubleLittleEndian(payload, 10.0);

        Assert.Throws<InvalidDataException>(() => SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>>
        {
            ["air.simdef"] = AppendSection(airPack, 31, 0, 1, payload),
        }));
        Assert.Throws<InvalidDataException>(() => SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>>
        {
            ["ord.simdef"] = AppendSection(ordnancePack, 31, 1, 1, payload),
        }));
        Assert.Throws<InvalidDataException>(() => SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>>
        {
            ["ord.simdef"] = AppendSection(ordnancePack, 31, 0, 2, payload),
        }));
        Assert.Throws<InvalidDataException>(() => SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>>
        {
            ["ord.simdef"] = AppendSection(ordnancePack, 31, 0, 1, payload[..4]),
        }));
        Assert.Throws<InvalidDataException>(() => SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>>
        {
            ["ord.simdef"] = AppendSection(ordnancePack, 31, 0, 1, [.. payload, 0]),
        }));
    }

    [Fact]
    public void SingleBodyBatteryBudgetMatchesLegacyUntilDeadlineThenStopsEveryUpdate()
    {
        const double BatteryS = 0.25;
        SimDefSet limitedAssets = LoadAssets("max_battery_s: 0.25");
        SimDefSet baselineAssets = LoadAssets();
        const double WorldDt = 0.05;
        var initial = new OrdnanceState(
            new Vec3d(0, 0, 5000),
            new Vec3d(500, 0, 0),
            new Quatd(0, 0, 0, 1),
            default,
            0.0);
        var target = new OrdnanceTrackEstimate(
            true,
            new Vec3d(2000, 80, 5000),
            new Vec3d(0, -10, 0),
            default);
        SimWorld limited = SimWorld.CreateOrdnance(WorldDt, 7, 4, 8, limitedAssets, "ord.simdef", "air.simdef", in initial);
        SimWorld baseline = SimWorld.CreateOrdnance(WorldDt, 7, 4, 8, baselineAssets, "ord.simdef", "air.simdef", in initial);
        limited.SetOrdnanceTrack(target);
        baseline.SetOrdnanceTrack(target);
        Assert.False(limited.HasOrdnanceBatteryExpired);

        int allowedSteps = (int)Math.Round(BatteryS / WorldDt);
        for (int i = 0; i < allowedSteps; i++)
        {
            SimWorld.AdvanceSteps(ref limited, default, 1, WorldDt);
            SimWorld.AdvanceSteps(ref baseline, default, 1, WorldDt);
            Assert.Equal(baseline.OrdnanceState.PositionM.X, limited.OrdnanceState.PositionM.X, 12);
            Assert.Equal(baseline.OrdnanceState.PositionM.Y, limited.OrdnanceState.PositionM.Y, 12);
            Assert.Equal(baseline.OrdnanceState.PositionM.Z, limited.OrdnanceState.PositionM.Z, 12);
            Assert.Equal(baseline.OrdnanceState.VelocityMps.X, limited.OrdnanceState.VelocityMps.X, 12);
            Assert.Equal(baseline.OrdnanceState.VelocityMps.Y, limited.OrdnanceState.VelocityMps.Y, 12);
            Assert.Equal(baseline.OrdnanceState.VelocityMps.Z, limited.OrdnanceState.VelocityMps.Z, 12);
            Assert.Equal(baseline.OrdnanceState.FlightTimeS, limited.OrdnanceState.FlightTimeS, 12);
            if (i + 1 < allowedSteps)
            {
                Assert.False(limited.HasOrdnanceBatteryExpired);
            }
        }

        Assert.Equal(BatteryS, limited.OrdnanceState.FlightTimeS, 12);
        Assert.True(limited.HasOrdnanceBatteryExpired);
        Assert.False(baseline.HasOrdnanceBatteryExpired);
        OrdnanceState frozenState = limited.OrdnanceState;
        OrdnanceGuidanceState frozenGuidance = limited.OrdnanceGuidanceState;
        SimWorld.AdvanceSteps(ref limited, default, 1, WorldDt);
        Assert.Equal(frozenState, limited.OrdnanceState);
        Assert.Equal(frozenGuidance, limited.OrdnanceGuidanceState);

        SimWorld.AdvanceSteps(ref baseline, default, 1, WorldDt);
        Assert.True(baseline.OrdnanceState.FlightTimeS > BatteryS);
        Assert.True(baseline.OrdnanceState.VelocityMps.X != frozenState.VelocityMps.X ||
            baseline.OrdnanceState.PositionM.X != frozenState.PositionM.X);
    }

    [Fact]
    public void RunShotStopsAtLiveBatteryDeadlineAndDoesNotDetonateAfterward()
    {
        const double WorldDt = 0.025;
        SimDefSet limitedAssets = LoadAssets("max_battery_s: 0.25");
        SimDefSet baselineAssets = LoadAssets();
        var initial = new OrdnanceState(
            new Vec3d(0, 0, 5000),
            new Vec3d(500, 0, 0),
            new Quatd(0, 0, 0, 1),
            default,
            0.0);
        var targetPosition = new Vec3d(1500, 0, 5000);
        var warhead = new WarheadParameters(0.1, 25.0, 0.8, 4.0, 100.0, 2.0);
        SimWorld limited = SimWorld.CreateOrdnance(WorldDt, 21, 4, 8, limitedAssets, "ord.simdef", "air.simdef", in initial);
        SimWorld baseline = SimWorld.CreateOrdnance(WorldDt, 21, 4, 8, baselineAssets, "ord.simdef", "air.simdef", in initial);
        var limitedRng = Xoroshiro128Plus.FromSeed(21);
        var baselineRng = Xoroshiro128Plus.FromSeed(21);

        LethalityOutcome limitedOutcome = TerminalLethality.RunShot(
            ref limited, in warhead, targetPosition, default, default, 1500, ref limitedRng);
        LethalityOutcome baselineOutcome = TerminalLethality.RunShot(
            ref baseline, in warhead, targetPosition, default, default, 1500, ref baselineRng);

        Assert.False(limitedOutcome.Detonated);
        Assert.True(limited.HasOrdnanceBatteryExpired);
        Assert.Equal(0.25, limited.OrdnanceState.FlightTimeS, 12);
        Assert.True(baselineOutcome.Detonated);
        Assert.True(baseline.OrdnanceState.FlightTimeS > 0.25);
    }

    [Fact]
    public void MultiBodyBatteryExpiryDespawnsOrdnanceWithEventAndIgnoresTheNextStep()
    {
        const double WorldDt = 0.05;
        SimDefSet assets = LoadAssets("max_battery_s: 0.25");
        SimWorld world = SimWorld.CreateMultiBody(WorldDt, 99, 8, 32, assets.ConfigSetHash);
        var initial = new OrdnanceState(
            new Vec3d(0, 0, 5000),
            new Vec3d(500, 0, 0),
            new Quatd(0, 0, 0, 1),
            default,
            0.0);
        EntityHandle missile = world.SpawnOrdnance(assets, "ord.simdef", "air.simdef", in initial, faction: 1);

        SimWorld clone = SimWorld.CreateMultiBody(WorldDt, 0, 8, 32, assets.ConfigSetHash);
        SimWorld.CloneForScratch(in world, ref clone);
        byte[] initialLiveHash = new byte[32];
        byte[] initialCloneHash = new byte[32];
        SimWorld.ComputeStateHash(in world, initialLiveHash);
        SimWorld.ComputeStateHash(in clone, initialCloneHash);
        Assert.Equal(initialLiveHash, initialCloneHash);

        for (int i = 0; i < 5; i++)
        {
            SimWorld.AdvanceSteps(ref world, default, 1, WorldDt);
            SimWorld.AdvanceSteps(ref clone, default, 1, WorldDt);
            Assert.True(world.Entities.IsAlive(missile));
            byte[] stepLiveHash = new byte[32];
            byte[] stepCloneHash = new byte[32];
            SimWorld.ComputeStateHash(in world, stepLiveHash);
            SimWorld.ComputeStateHash(in clone, stepCloneHash);
            Assert.Equal(stepLiveHash, stepCloneHash);
        }

        Assert.True(world.TryGetOrdnanceState(missile, out OrdnanceState before, out _));
        Assert.Equal(0.25, before.FlightTimeS, 12);
        SimWorld.AdvanceSteps(ref world, default, 1, WorldDt);
        Assert.False(world.Entities.IsAlive(missile));
        Assert.False(world.TryGetOrdnanceState(missile, out _, out _));

        SimWorld.AdvanceSteps(ref clone, default, 1, WorldDt);
        Assert.False(clone.Entities.IsAlive(missile));
        byte[] liveHash = new byte[32];
        byte[] cloneHash = new byte[32];
        SimWorld.ComputeStateHash(in world, liveHash);
        SimWorld.ComputeStateHash(in clone, cloneHash);
        Assert.Equal(liveHash, cloneHash);

        // Post-despawn tick produces no extra expiry events and keeps the world consistent with clone.
        SimWorld.AdvanceSteps(ref world, default, 1, WorldDt);
        SimWorld.AdvanceSteps(ref clone, default, 1, WorldDt);
        Assert.False(world.Entities.IsAlive(missile));
        Assert.False(world.TryGetOrdnanceState(missile, out _, out _));
        SimWorld.ComputeStateHash(in world, liveHash);
        SimWorld.ComputeStateHash(in clone, cloneHash);
        Assert.Equal(liveHash, cloneHash);

        SimSnapshot snapshot = SimWorld.CaptureSnapshot(in world);
        Span<CausalEvent> events = stackalloc CausalEvent[8];
        int count = world.Events.Drain(events);
        Assert.Equal(1, count);
        Assert.Equal(EventCode.BatteryExpired, events[0].Code);
        Assert.Equal(ReasonCode.None, events[0].Reason);
        Assert.Equal(missile, events[0].Subject);
        Assert.Equal(default, events[0].Target);

        SimWorld scratch = SimWorld.CreateMultiBody(WorldDt, 0, 8, 32, assets.ConfigSetHash);
        Assert.True(SimWorld.TryRestoreSnapshot(in snapshot, ref scratch));
        byte[] restoredHash = new byte[32];
        SimWorld.ComputeStateHash(in scratch, restoredHash);
        Assert.Equal(liveHash, restoredHash);
    }

    [Fact]
    public void SubTimestepBatteryDesignatesTheOrdnanceExpiredBeforeAnyIntegration()
    {
        const double WorldDt = 0.05;
        SimDefSet assets = LoadAssets("max_battery_s: 0.001");
        SimDefSet baselineAssets = LoadAssets();
        var initial = new OrdnanceState(
            new Vec3d(0, 0, 5000),
            new Vec3d(500, 0, 0),
            new Quatd(0, 0, 0, 1),
            default,
            0.0);
        SimWorld world = SimWorld.CreateMultiBody(WorldDt, 99, 8, 32, assets.ConfigSetHash);
        EntityHandle missile = world.SpawnOrdnance(assets, "ord.simdef", "air.simdef", in initial);
        SimWorld baselineWorld = SimWorld.CreateMultiBody(WorldDt, 99, 8, 32, baselineAssets.ConfigSetHash);
        EntityHandle baselineMissile = baselineWorld.SpawnOrdnance(baselineAssets, "ord.simdef", "air.simdef", in initial);

        SimWorld.AdvanceSteps(ref world, default, 1, WorldDt);
        SimWorld.AdvanceSteps(ref baselineWorld, default, 1, WorldDt);

        Assert.Equal(1UL, world.Tick);
        Assert.False(world.Entities.IsAlive(missile));
        Assert.False(world.TryGetOrdnanceState(missile, out _, out _));
        Assert.True(baselineWorld.Entities.IsAlive(baselineMissile));
        Assert.True(baselineWorld.TryGetOrdnanceState(baselineMissile, out OrdnanceState movedState, out _));
        Assert.True(movedState.FlightTimeS > initial.FlightTimeS);
        Assert.True(movedState.PositionM.X > initial.PositionM.X);

        Span<CausalEvent> events = stackalloc CausalEvent[8];
        int count = world.Events.Drain(events);
        Assert.Equal(1, count);
        Assert.Equal(EventCode.BatteryExpired, events[0].Code);
        Assert.Equal(ReasonCode.None, events[0].Reason);
        Assert.Equal(missile, events[0].Subject);

        // Post-despawn tick must stay silent and not re-emit BatteryExpired.
        SimWorld.AdvanceSteps(ref world, default, 1, WorldDt);
        Assert.Equal(2UL, world.Tick);
        Assert.False(world.Entities.IsAlive(missile));
        Assert.Equal(0, world.Events.Drain(events));
    }

    [Fact]
    public void SingleBodySnapshotCloneAndHashMatchAcrossBatteryExpiry()
    {
        const double WorldDt = 0.05;
        SimDefSet assets = LoadAssets("max_battery_s: 0.25");
        var initial = new OrdnanceState(
            new Vec3d(0, 0, 5000),
            new Vec3d(500, 0, 0),
            new Quatd(0, 0, 0, 1),
            default,
            0.0);
        var target = new OrdnanceTrackEstimate(
            true,
            new Vec3d(2000, 80, 5000),
            new Vec3d(0, -10, 0),
            default);

        SimWorld live = SimWorld.CreateOrdnance(WorldDt, 7, 4, 8, assets, "ord.simdef", "air.simdef", in initial);
        live.SetOrdnanceTrack(target);
        SimWorld.AdvanceSteps(ref live, default, 5, WorldDt);
        Assert.True(live.HasOrdnanceBatteryExpired);

        SimWorld clone = SimWorld.CreateOrdnance(WorldDt, 0, 4, 8, assets, "ord.simdef", "air.simdef", in initial);
        SimWorld.CloneForScratch(in live, ref clone);
        SimSnapshot expiredSnapshot = SimWorld.CaptureSnapshot(in live);

        byte[] liveHash = new byte[32];
        byte[] cloneHash = new byte[32];
        byte[] restoredHash = new byte[32];
        SimWorld.ComputeStateHash(in live, liveHash);
        SimWorld.ComputeStateHash(in clone, cloneHash);
        Assert.Equal(liveHash, cloneHash);

        // Advancing an expired single-body world leaves both live and clone identical.
        SimWorld.AdvanceSteps(ref live, default, 2, WorldDt);
        SimWorld.AdvanceSteps(ref clone, default, 2, WorldDt);
        SimWorld.ComputeStateHash(in live, liveHash);
        SimWorld.ComputeStateHash(in clone, cloneHash);
        Assert.Equal(liveHash, cloneHash);

        // Wait: live has Tick incremented on post-expiry AdvanceSteps whereas expiredSnapshot captured at Tick=5;
        // verify snapshot captured at expiry restores cleanly and advancing it matches live.
        SimWorld restored = SimWorld.CreateOrdnance(WorldDt, 0, 4, 8, assets, "ord.simdef", "air.simdef", in initial);
        Assert.True(SimWorld.TryRestoreSnapshot(in expiredSnapshot, ref restored));
        SimWorld.AdvanceSteps(ref restored, default, 2, WorldDt);
        SimWorld.ComputeStateHash(in restored, restoredHash);
        Assert.Equal(liveHash, restoredHash);
    }

    [Fact]
    public void UnguidedOrdnanceDynamicsStepStopsAtBatteryExpiryInDirectAndWorldExecution()
    {
        const double WorldDt = 0.05;
        SimDefSet assets = LoadUnguidedAssets("max_battery_s: 0.25");
        var setup = new OrdnanceSetup(
            assets.Ordnances["ord_unguided.simdef"],
            assets.Atmospheres["air.simdef"],
            "ord_unguided.simdef",
            "air.simdef");
        var initial = new OrdnanceState(
            new Vec3d(0, 0, 5000),
            new Vec3d(400, 0, 0),
            new Quatd(0, 0, 0, 1),
            default,
            0.0);

        OrdnanceState current = initial;
        for (int i = 0; i < 5; i++)
        {
            current = OrdnanceDynamics.Step(setup, in current, i * WorldDt, WorldDt);
        }

        Assert.Equal(0.25, current.FlightTimeS, 12);
        OrdnanceState afterExpiry = OrdnanceDynamics.Step(setup, in current, 5 * WorldDt, WorldDt);
        Assert.Equal(current, afterExpiry);

        // Multi-body world with unguided ordnance despawns at expiry with BatteryExpired event.
        SimWorld world = SimWorld.CreateMultiBody(WorldDt, 17, 8, 32, assets.ConfigSetHash);
        EntityHandle rocket = world.SpawnOrdnance(assets, "ord_unguided.simdef", "air.simdef", in initial, faction: 1);
        SimWorld.AdvanceSteps(ref world, default, 5, WorldDt);
        Assert.True(world.Entities.IsAlive(rocket));
        SimWorld.AdvanceSteps(ref world, default, 1, WorldDt);
        Assert.False(world.Entities.IsAlive(rocket));
        CausalEvent[] drained = DrainEvents(ref world);
        Assert.Single(drained);
        Assert.Equal(EventCode.BatteryExpired, drained[0].Code);
        Assert.Equal(rocket, drained[0].Subject);
    }

    [Fact]
    public void MultiBodyExpiryWithMountedSensorsRcsAndThermalCleansRfAndThermalStateAndReusesTrackPool()
    {
        const double WorldDt = 0.05;
        string airYaml = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "air.yaml"));
        const string radarYaml = """
            role: radar
            aperture:
              steering: esa
              angle_tracker: monopulse
              antenna:
                mainlobe_gain_lin: 4000.0
                sidelobe_gain_lin: 0.5
                half_beamwidth_rad: 0.6
              azimuth_half_width_rad: 1.0471975511965976
              elevation_half_width_rad: 0.5235987755982988
              bar_count: 1
              mechanical_slew_rate_radps: 2.0
              dwell_budget_s_per_sec: 1.0
              total_tr_modules: 1000
              nominal_dwell_s: 0.008
              ram_dwell_s: 0.004
              search_rate_hz: 15.0
              track_rate_hz: 30.0
              terminal_stt_rate_hz: 60.0
            waveform:
              band: x
              kind: pulse_doppler_mprf
              coherence: coherent_pulse_doppler
              prf_regime: mprf
              polarization: horizontal
              eccm_flags: [slb, slc]
              center_frequency_hz: 10000000000.0
              bandwidth_hz: 200000.0
              prf_hz: 15000.0
              pulse_width_s: 0.000002
              hop_set_size: 4
              peak_power_w: 25000.0
              system_loss_lin: 1.5
            receiver:
              role: two_way_radar
              passband: x
              coherence: coherent_pulse_doppler
              angle_tracker: monopulse
              steering: esa
              polarization: horizontal
              eccm_flags: [slb, slc]
              center_frequency_hz: 10000000000.0
              bandwidth_hz: 200000.0
              noise_figure_lin: 2.5
              min_detectable_signal_w: 1e-14
              system_loss_lin: 1.5
              antenna:
                mainlobe_gain_lin: 4000.0
                sidelobe_gain_lin: 0.5
                half_beamwidth_rad: 0.6
            tracker:
              init_m: 2
              init_n: 3
              coast_threshold_s: 2.0
              drop_threshold_s: 5.0
              gate_gamma: 500.0
              default_angle_range_m: 30000.0
              accel_decay_tau_s: 1.5
              max_tracks: 16
              imm:
                cv_process_noise_m2ps3: 2.0
                ca_process_noise_m2ps5: 400.0
                transition_cv_to_cv: 0.96
                transition_ca_to_ca: 0.92
                initial_vel_sigma_mps: 30.0
                initial_accel_sigma_mps2: 15.0
            """;
        string sensorOrdYaml = BuildOrdnanceYaml("max_battery_s: 0.15") + """

            rcs:
              nose_m2: 0.05
              beam_m2: 0.2
              tail_m2: 0.1
            thermal_source:
              profile: default_rocket_motor
            sensor_mounts:
              - kind: radar
                asset: sensors/radar.simdef
                offset_body_m: [1.0, 0.0, 0.0]
            """;

        SimDefSet assets = SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>>
        {
            ["air.simdef"] = ConfigBaker.Bake(airYaml),
            ["sensors/radar.simdef"] = ConfigBaker.Bake(radarYaml),
            ["sensor_ord.simdef"] = ConfigBaker.Bake(sensorOrdYaml),
        });
        assets.VerifySensorMounts();

        // Tight trackCapacity = 16 forces track-pool block reclamation via ClearRfSlot on despawn.
        SimWorld world = SimWorld.CreateMultiBody(WorldDt, 77UL, 8, 32, assets.ConfigSetHash, trackPoolCapacity: 16);
        var initial = new OrdnanceState(
            new Vec3d(0, 0, 5000),
            new Vec3d(400, 0, 0),
            new Quatd(0, 0, 0, 1),
            default,
            0.0);
        EntityHandle first = world.SpawnOrdnance(assets, "sensor_ord.simdef", "air.simdef", in initial, faction: 1);
        world.SetRadarCommand(first, new RadarCommand { PowerOn = true, Mode = RfRadarMode.Rws });

        // Spawning a second 16-track radar while the first is alive exhausts the 16-slot track pool.
        Assert.Throws<InvalidOperationException>(() =>
            world.SpawnOrdnance(assets, "sensor_ord.simdef", "air.simdef", in initial, faction: 2));

        // 0.15 s budget -> 3 valid steps, step 4 expires and despawns `first`, invoking ClearRfSlot.
        SimWorld.AdvanceSteps(ref world, default, 4, WorldDt);
        Assert.False(world.Entities.IsAlive(first));
        CausalEvent[] events = DrainEvents(ref world);
        Assert.Contains(events, e => e.Code == EventCode.BatteryExpired && e.Subject == first);

        // Now the 16-slot track block is freed and a new radar-equipped missile spawns cleanly.
        EntityHandle second = world.SpawnOrdnance(assets, "sensor_ord.simdef", "air.simdef", in initial, faction: 2);
        Assert.True(world.Entities.IsAlive(second));

        // Verify snapshot/clone/hash determinism on the recycled world.
        SimSnapshot snapshot = SimWorld.CaptureSnapshot(in world);
        SimWorld restored = SimWorld.CreateMultiBody(WorldDt, 0UL, 8, 32, assets.ConfigSetHash, trackPoolCapacity: 16);
        Assert.True(SimWorld.TryRestoreSnapshot(in snapshot, ref restored));
        byte[] worldHash = new byte[32];
        byte[] restoredHash = new byte[32];
        SimWorld.ComputeStateHash(in world, worldHash);
        SimWorld.ComputeStateHash(in restored, restoredHash);
        Assert.Equal(worldHash, restoredHash);
    }

    [Fact]
    public void RunShotStepZeroBatteryExpiryWritesNonZeroFailureReplay()
    {
        const double WorldDt = 0.05;
        SimDefSet assets = LoadAssets("max_battery_s: 0.001");
        var initial = new OrdnanceState(
            new Vec3d(100.0, 20.0, 5000.0),
            new Vec3d(500.0, 0.0, 0.0),
            new Quatd(0, 0, 0, 1),
            default,
            0.0);
        var targetPos = new Vec3d(1100.0, 20.0, 5000.0);
        var warhead = new WarheadParameters(0.1, 25.0, 0.8, 4.0, 100.0, 2.0);
        SimWorld world = SimWorld.CreateOrdnance(WorldDt, 21, 4, 8, assets, "ord.simdef", "air.simdef", in initial);
        Assert.True(world.HasOrdnanceBatteryExpired);

        var rng = Xoroshiro128Plus.FromSeed(21);
        using var replayStream = new MemoryStream();
        LethalityOutcome outcome = TerminalLethality.RunShot(
            ref world, in warhead, targetPos, default, default, 100, ref rng, replayStream);

        Assert.False(outcome.Detonated);
        Assert.False(outcome.Armed);
        Assert.Equal(1000.0, outcome.Cpa.MissDistanceM, 9);
        Assert.Equal(0.0, outcome.Cpa.FlightTimeS, 12);
        Assert.True(replayStream.Length > 18 + 386);

        replayStream.Position = 0;
        using var reader = new BinaryReader(replayStream, System.Text.Encoding.UTF8);
        Assert.Equal("SKYDWELL_REPLAY_V1", System.Text.Encoding.ASCII.GetString(reader.ReadBytes(18)));
        Assert.Equal(world.ConfigSetHash, reader.ReadUInt64());
        Assert.Equal(0UL, reader.ReadUInt64()); // tick
        Assert.Equal(WorldDt, reader.ReadDouble(), 12);
        Assert.NotEqual(0UL, reader.ReadUInt64()); // non-zero rngStateHash
        for (int i = 0; i < 6; i++)
        {
            _ = reader.ReadDouble(); // warhead fields
        }

        Assert.False(reader.ReadBoolean()); // Armed
        Assert.False(reader.ReadBoolean()); // Detonated
        Assert.Equal(1000.0, reader.ReadDouble(), 9); // missDistanceM
        Assert.Equal(0.0, reader.ReadDouble(), 12);   // flightTimeS
        Assert.Equal(0.0, reader.ReadDouble(), 12);   // depositedEnergyJ
        Assert.Equal(0u, reader.ReadUInt32());        // kills
        // weaponBefore (14 doubles): non-zero position and unit quaternion (0, 0, 0, 1)
        Assert.Equal(100.0, reader.ReadDouble(), 9);
        Assert.Equal(20.0, reader.ReadDouble(), 9);
        Assert.Equal(5000.0, reader.ReadDouble(), 9);
        for (int i = 0; i < 3; i++)
        {
            _ = reader.ReadDouble(); // velocity
        }

        Assert.Equal(0.0, reader.ReadDouble(), 12);
        Assert.Equal(0.0, reader.ReadDouble(), 12);
        Assert.Equal(0.0, reader.ReadDouble(), 12);
        Assert.Equal(1.0, reader.ReadDouble(), 12);
        for (int i = 0; i < 4; i++)
        {
            _ = reader.ReadDouble(); // bodyRates (3) + flightTimeS (1)
        }

        for (int i = 0; i < 14; i++)
        {
            _ = reader.ReadDouble(); // weaponAfter
        }

        Assert.Equal(1100.0, reader.ReadDouble(), 9); // targetStart.X
        Assert.Equal(20.0, reader.ReadDouble(), 9);
        Assert.Equal(5000.0, reader.ReadDouble(), 9);
        Assert.Equal(1100.0, reader.ReadDouble(), 9); // targetEnd.X
        Assert.Equal(20.0, reader.ReadDouble(), 9);
        Assert.Equal(5000.0, reader.ReadDouble(), 9);
        Assert.Equal(0u, reader.ReadUInt32()); // eventCount
        Assert.Equal("Ordnance battery expired before step", reader.ReadString());
    }

    [Fact]
    public void MultiBodyExpiryPreventsProximityDetonationThatWouldOtherwiseHit()
    {
        const double WorldDt = 0.05;
        SimDefSet limitedAssets = LoadMultiBodyAssets("max_battery_s: 0.05");
        SimDefSet baselineAssets = LoadMultiBodyAssets();
        SimWorld limited = SimWorld.CreateMultiBody(WorldDt, 99, 8, 32, limitedAssets.ConfigSetHash);
        SimWorld baseline = SimWorld.CreateMultiBody(WorldDt, 99, 8, 32, baselineAssets.ConfigSetHash);
        var targetInit = new FlightState(
            new Vec3d(50, 0, 5000),
            default,
            new Quatd(0, 0, 0, 1),
            default);
        var ordnanceInit = new OrdnanceState(
            new Vec3d(0, 0, 5000),
            new Vec3d(500, 0, 0),
            new Quatd(0, 0, 0, 1),
            default,
            0.0);
        var warhead = new WarheadParameters(0.0, 15.0, 0.8, 4.0, 100.0, 2.0);
        SpawnPair(limited, limitedAssets, in targetInit, in ordnanceInit, in warhead);
        SpawnPair(baseline, baselineAssets, in targetInit, in ordnanceInit, in warhead);

        SimWorld.AdvanceSteps(ref limited, default, 1, WorldDt);
        SimWorld.AdvanceSteps(ref baseline, default, 1, WorldDt);
        Assert.Empty(DrainEvents(world: ref limited));
        Assert.Empty(DrainEvents(world: ref baseline));

        SimWorld.AdvanceSteps(ref limited, default, 1, WorldDt);
        SimWorld.AdvanceSteps(ref baseline, default, 1, WorldDt);
        CausalEvent[] limitedEvents = DrainEvents(world: ref limited);
        CausalEvent[] baselineEvents = DrainEvents(world: ref baseline);
        Assert.Single(limitedEvents);
        Assert.Equal(EventCode.BatteryExpired, limitedEvents[0].Code);
        Assert.Contains(baselineEvents, item => item.Code == EventCode.FuzeTriggered);
        Assert.Contains(baselineEvents, item => item.Code == EventCode.EntityDestroyed);
    }

    private static SimDefSet LoadAssets(string? batteryLine = null)
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"skydwell-battery-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string airYaml = Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "air.yaml");
            string ordYaml = Path.Combine(tempDir, "ord.yaml");
            File.WriteAllText(ordYaml, BuildOrdnanceYaml(batteryLine));
            File.WriteAllBytes(Path.Combine(tempDir, "air.simdef"), ConfigBaker.Bake(File.ReadAllText(airYaml)));
            File.WriteAllBytes(Path.Combine(tempDir, "ord.simdef"), ConfigBaker.Bake(File.ReadAllText(ordYaml)));
            return SimDef.LoadDirectory(tempDir, PackFiles);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    private static SimDefSet LoadUnguidedAssets(string? batteryLine = null)
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"skydwell-battery-unguided-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string airYaml = Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "air.yaml");
            string battery = batteryLine is null ? string.Empty : batteryLine + "\n";
            string unguidedYaml = $$"""
                role: ordnance
                launch_mass_kg: 85.0
                inertia_kgm2: [0.25, 42.0]
                reference:
                  area_m2: 0.0127
                  length_m: 2.87
                {{battery}}aero:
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
                      burn_time_s: 3.0
                      propellant_mass_kg: 27.0
                      sea_level_thrust_n: 12000.0
                      vacuum_thrust_n: 13500.0
                """;
            File.WriteAllBytes(Path.Combine(tempDir, "air.simdef"), ConfigBaker.Bake(File.ReadAllText(airYaml)));
            File.WriteAllBytes(Path.Combine(tempDir, "ord_unguided.simdef"), ConfigBaker.Bake(unguidedYaml));
            return SimDef.LoadDirectory(tempDir, ["air.simdef", "ord_unguided.simdef"]);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    private static SimDefSet LoadMultiBodyAssets(string? batteryLine = null)
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"skydwell-battery-multi-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string airYaml = Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "air.yaml");
            string planeYaml = Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "synthetic-airframe.yaml");
            string ordYaml = Path.Combine(tempDir, "ord.yaml");
            File.WriteAllText(ordYaml, BuildOrdnanceYaml(batteryLine));
            File.WriteAllBytes(Path.Combine(tempDir, "air.simdef"), ConfigBaker.Bake(File.ReadAllText(airYaml)));
            File.WriteAllBytes(Path.Combine(tempDir, "plane.simdef"), ConfigBaker.Bake(File.ReadAllText(planeYaml)));
            File.WriteAllBytes(Path.Combine(tempDir, "ord.simdef"), ConfigBaker.Bake(File.ReadAllText(ordYaml)));
            return SimDef.LoadDirectory(tempDir, ["air.simdef", "ord.simdef", "plane.simdef"]);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    private static void SpawnPair(
        SimWorld world,
        SimDefSet assets,
        in FlightState targetInit,
        in OrdnanceState ordnanceInit,
        in WarheadParameters warhead)
    {
        _ = world.SpawnAirframe(assets, "plane.simdef", "air.simdef", null, in targetInit, faction: 2);
        _ = world.SpawnOrdnance(
            assets,
            "ord.simdef",
            "air.simdef",
            in ordnanceInit,
            warhead: in warhead,
            hasWarhead: true,
            faction: 1);
    }

    private static CausalEvent[] DrainEvents(ref SimWorld world)
    {
        Span<CausalEvent> buffer = stackalloc CausalEvent[16];
        int count = world.Events.Drain(buffer);
        return buffer[..count].ToArray();
    }

    private static string BuildOrdnanceYaml(string? batteryLine = null)
    {
        string battery = batteryLine is null ? string.Empty : batteryLine + "\n";
        return $$"""
            role: ordnance
            launch_mass_kg: 85.0
            inertia_kgm2: [0.25, 42.0]
            reference:
              area_m2: 0.0127
              length_m: 2.87
            {{battery}}aero:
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
                  burn_time_s: 3.0
                  propellant_mass_kg: 27.0
                  sea_level_thrust_n: 12000.0
                  vacuum_thrust_n: 13500.0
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
              tvc_max_rad: 0.20
              tvc_rate_radps: 8.0
              tvc_arm_m: 1.3
              max_accel_mps2: 400.0
              max_aoa_rad: 0.45
              max_rate_radps: 6.0
              handoff_cone_rad: 1.0471975511965976
              rate_kp: 12.0
              aoa_kp: 5.0
            """;
    }

    private static int FindSectionPayloadOffset(byte[] pack, ushort sectionId)
    {
        ushort count = BinaryPrimitives.ReadUInt16LittleEndian(pack.AsSpan(14, 2));
        int offset = SimDef.HeaderSize;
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

    private static byte[] AppendSection(byte[] pack, ushort sectionId, ushort flags, ushort version, byte[] payload)
    {
        int sectionBytes = SimDef.SectionHeaderSize + payload.Length;
        byte[] result = new byte[pack.Length + sectionBytes];
        pack.CopyTo(result, 0);
        int offset = pack.Length;
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(offset, 2), sectionId);
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(offset + 2, 2), flags);
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(offset + 4, 2), version);
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(offset + 6, 2), 0);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(offset + 8, 4), checked((uint)payload.Length));
        payload.CopyTo(result, offset + SimDef.SectionHeaderSize);
        ushort count = BinaryPrimitives.ReadUInt16LittleEndian(pack.AsSpan(14, 2));
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(14, 2), checked((ushort)(count + 1)));
        BinaryPrimitives.WriteUInt32LittleEndian(
            result.AsSpan(16, 4),
            checked((uint)(result.Length - SimDef.HeaderSize)));
        return result;
    }
}
