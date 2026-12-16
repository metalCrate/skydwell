using System;
using System.Collections.Generic;
using System.IO;
using SimCli;
using SimCore;
using SimCore.Contracts;
using Xunit;

namespace SimTests;

public sealed class MultiBodySoaTests
{
    private const double Dt = 1.0 / 120.0;

    private static SimDefSet LoadMultiBodyAssets()
    {
        string airYaml = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "air.yaml"));
        string planeYaml = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "synthetic-airframe.yaml"));
        const string ordYaml = """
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
        const string chaffYaml = """
            role: ballistic
            kind: chaff
            mass_kg: 0.2
            caliber_m: 0.05
            dispersion_rad: 0.0
            cd_curve:
              - [0.0, 1.2]
              - [2.0, 1.2]
            decoy:
              bloom_time_s: 0.2
              bloom_area_multiplier: 15.0
              burn_time_s: 10.0
              peak_intensity: 1.0
            """;

        var map = new Dictionary<string, ReadOnlyMemory<byte>>
        {
            ["air.simdef"] = ConfigBaker.Bake(airYaml),
            ["plane.simdef"] = ConfigBaker.Bake(planeYaml),
            ["ord.simdef"] = ConfigBaker.Bake(ordYaml),
            ["chaff.simdef"] = ConfigBaker.Bake(chaffYaml),
        };
        return SimDef.Load(map);
    }

    [Fact]
    public void MultiBodyPoolsStepLethalitySnapshotScratchAndZeroAllocate()
    {
        SimDefSet assets = LoadMultiBodyAssets();
        SimWorld world = SimWorld.CreateMultiBody(Dt, 12345UL, 16, 64, assets.ConfigSetHash);

        var shooterInit = new FlightState(new Vec3d(0, 0, 5000), new Vec3d(200, 0, 0), new Quatd(0, 0, 0, 1), default);
        var targetInit = new FlightState(new Vec3d(2500, 0, 5000), new Vec3d(-150, 0, 0), new Quatd(0, 0, 1, 0), default);
        EntityHandle shooter = world.SpawnAirframe(assets, "plane.simdef", "air.simdef", null, in shooterInit, faction: 1);
        EntityHandle target = world.SpawnAirframe(assets, "plane.simdef", "air.simdef", null, in targetInit, faction: 2);
        EntityHandle chaff = world.SpawnBallistic(assets, "chaff.simdef", "air.simdef", new BallisticState(new Vec3d(2450, 0, 5000), new Vec3d(-150, 0, 0), 0.0, true, 1.0), owner: target);

        var warhead = new WarheadParameters(0.2, 15.0, 0.6, 5.0, 100.0, 2.0);
        EntityHandle missile = world.SpawnOrdnance(
            assets,
            "ord.simdef",
            "air.simdef",
            new OrdnanceState(new Vec3d(100, 0, 5000), new Vec3d(250, 0, 0), new Quatd(0, 0, 0, 1), default, 0.0),
            owner: shooter,
            warhead: in warhead,
            hasWarhead: true,
            faction: 1);

        // Snapshot & scratch parity before stepping
        SimSnapshot snap = SimWorld.CaptureSnapshot(in world);
        SimWorld scratch = SimWorld.CreateMultiBody(Dt, 0UL, 16, 64, assets.ConfigSetHash);
        SimWorld.CloneForScratch(in world, ref scratch);

        Span<byte> hashBefore = stackalloc byte[32];
        Span<byte> hashScratchBefore = stackalloc byte[32];
        SimWorld.ComputeStateHash(in world, hashBefore);
        SimWorld.ComputeStateHash(in scratch, hashScratchBefore);
        Assert.Equal(hashBefore.ToArray(), hashScratchBefore.ToArray());

        // Step scratch forward and confirm live world is untouched
        SimWorld.AdvanceSteps(ref scratch, default, 10, Dt);
        Span<byte> hashLiveAfterScratch = stackalloc byte[32];
        SimWorld.ComputeStateHash(in world, hashLiveAfterScratch);
        Assert.Equal(hashBefore.ToArray(), hashLiveAfterScratch.ToArray());

        // Step live world with warmed zero-allocation loop until missile intercepts target
        for (int i = 0; i < 4; i++)
        {
            Assert.True(world.TryGetAirframeState(target, out FlightState tState, out _));
            world.SetOrdnanceTrack(missile, new OrdnanceTrackEstimate(true, tState.PositionM, tState.VelocityMps, default));
            SimWorld.AdvanceSteps(ref world, default, 1, Dt);
        }

        int gen0Before = GC.CollectionCount(0);
        long allocBefore = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 20; i++)
        {
            if (world.Entities.IsAlive(missile) && world.TryGetAirframeState(target, out FlightState tState, out _))
            {
                world.SetOrdnanceTrack(missile, new OrdnanceTrackEstimate(true, tState.PositionM, tState.VelocityMps, default));
            }

            SimWorld.AdvanceSteps(ref world, default, 1, Dt);
        }

        long allocBytes = GC.GetAllocatedBytesForCurrentThread() - allocBefore;
        int gen0Delta = GC.CollectionCount(0) - gen0Before;
        Assert.Equal(0L, allocBytes);
        Assert.Equal(0, gen0Delta);

        // Continue to intercept
        bool killed = false;
        for (int step = 0; step < 600; step++)
        {
            if (!world.Entities.IsAlive(missile))
            {
                killed = true;
                break;
            }

            if (world.TryGetAirframeState(target, out FlightState tState, out _))
            {
                world.SetOrdnanceTrack(missile, new OrdnanceTrackEstimate(true, tState.PositionM, tState.VelocityMps, default));
            }

            SimWorld.AdvanceSteps(ref world, default, 1, Dt);
        }

        Assert.True(killed, "Expected multi-body missile to detonate against target airframe.");
        Assert.False(world.Entities.IsAlive(missile));
        Assert.True(world.TryGetAirframeState(target, out _, out SubsystemKills kills));
        Assert.True((kills & SubsystemKills.AirframeDestroyed) != 0);
        Assert.True(world.TryGetBallisticState(chaff, out BallisticState chaffState));
        Assert.True(chaffState.FlightTimeS > 0.0);

        // Restore snapshot and confirm exact hash parity
        Span<byte> hashAfterKill = stackalloc byte[32];
        SimWorld.ComputeStateHash(in world, hashAfterKill);
        Assert.NotEqual(hashBefore.ToArray(), hashAfterKill.ToArray());
        Assert.True(SimWorld.TryRestoreSnapshot(in snap, ref world));
        Span<byte> hashRestored = stackalloc byte[32];
        SimWorld.ComputeStateHash(in world, hashRestored);
        Assert.Equal(hashBefore.ToArray(), hashRestored.ToArray());
    }

    [Fact]
    public void FailureReplayStreamReceivesNonLethalProximityMissWithoutCoreDiskIo()
    {
        SimDefSet assets = LoadMultiBodyAssets();
        SimWorld world = SimWorld.CreateMultiBody(Dt, 99UL, 8, 16, assets.ConfigSetHash);
        using var replayStream = new MemoryStream();
        world.SetFailureReplayStream(replayStream);

        EntityHandle shooter = world.SpawnAirframe(assets, "plane.simdef", "air.simdef", null,
            new FlightState(new Vec3d(-1000, 0, 5000), new Vec3d(200, 0, 0), new Quatd(0, 0, 0, 1), default));
        EntityHandle target = world.SpawnAirframe(assets, "plane.simdef", "air.simdef", null,
            new FlightState(new Vec3d(200, 8.0, 5000), new Vec3d(-100, 0, 0), new Quatd(0, 0, 1, 0), default));

        // High lethal energy threshold so proximity pass detonates with Kills == None
        var nonLethalWh = new WarheadParameters(0.0, 15.0, 0.8, 1.0, 1e12, 1.0);
        EntityHandle missile = world.SpawnOrdnance(assets, "ord.simdef", "air.simdef",
            new OrdnanceState(new Vec3d(0, 0, 5000), new Vec3d(500, 0, 0), new Quatd(0, 0, 0, 1), default, 0.0),
            owner: shooter, warhead: in nonLethalWh, hasWarhead: true);

        for (int i = 0; i < 120 && world.Entities.IsAlive(missile); i++)
        {
            world.SetOrdnanceTrack(missile, new OrdnanceTrackEstimate(true, new Vec3d(200, 8.0, 5000), default, default));
            SimWorld.AdvanceSteps(ref world, default, 1, Dt);
        }

        Assert.False(world.Entities.IsAlive(missile));
        Assert.True(replayStream.Length > 0);
        Assert.True(world.TryGetAirframeState(target, out _, out SubsystemKills kills));
        Assert.Equal(SubsystemKills.None, kills);
    }
}
