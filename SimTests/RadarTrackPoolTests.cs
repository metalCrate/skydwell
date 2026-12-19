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

/// <summary>
/// Per-radar track capacity (<c>tracker.max_tracks</c> / radar binary section 18) and the pooled
/// <c>TrackSlot</c> arena in <see cref="SimWorld"/>: YAML/binary round-trip and malformed-pack
/// rejection, runtime capacity enforcement up to 128 tracks (and 24+ simultaneous firm tracks),
/// zero-slot non-radar spawns, free-block coalescing, atomic spawn failure, snapshot/restore and
/// scratch-clone parity with schema 17, short-buffer track export, and the warmed zero-allocation gate.
/// </summary>
public sealed class RadarTrackPoolTests
{
    private const double Dt = 1.0 / 120.0;
    private const int HeaderSize = 20;
    private const int SectionHeaderSize = 12;
    private const int MaxTracksSectionId = 18;

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    [InlineData(64)]
    [InlineData(128)]
    [InlineData(256)]
    public void BakedMaxTracksRoundTripsThroughSimDefLoad(int maxTracks)
    {
        byte[] pack = ConfigBaker.Bake(BuildRadarYaml(maxTracks));
        Assert.Equal((ushort)SimDefRole.Radar, BinaryPrimitives.ReadUInt16LittleEndian(pack.AsSpan(12)));

        int sectionOffset = FindSectionOffset(pack, MaxTracksSectionId);
        Assert.True(sectionOffset >= HeaderSize, $"Expected radar pack to carry section {MaxTracksSectionId}.");
        Assert.Equal((ushort)0, BinaryPrimitives.ReadUInt16LittleEndian(pack.AsSpan(sectionOffset + 2)));
        Assert.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(pack.AsSpan(sectionOffset + 4)));
        Assert.Equal((ushort)0, BinaryPrimitives.ReadUInt16LittleEndian(pack.AsSpan(sectionOffset + 6)));
        Assert.Equal((uint)sizeof(int), BinaryPrimitives.ReadUInt32LittleEndian(pack.AsSpan(sectionOffset + 8)));
        Assert.Equal(maxTracks, BinaryPrimitives.ReadInt32LittleEndian(pack.AsSpan(sectionOffset + 12)));
        Assert.Equal(pack.Length, sectionOffset + SectionHeaderSize + sizeof(int));

        SimDefSet set = LoadRadarPack(RadarKey(maxTracks), pack);
        RadarDefinition radar = set.Radars[RadarKey(maxTracks)];
        Assert.Equal(maxTracks, radar.Tracker.MaxTracks);
        Assert.Equal(maxTracks, radar.Tracker.ResolveMaxTracks());
    }

    [Fact]
    public void OmittedAndExplicit16MaxTracksBakeByteIdenticallyWithoutSection18()
    {
        byte[] omitted = ConfigBaker.Bake(BuildRadarYaml());
        byte[] explicit16 = ConfigBaker.Bake(BuildRadarYaml(16));
        byte[] explicit4 = ConfigBaker.Bake(BuildRadarYaml(4));

        Assert.Equal(omitted, explicit16);
        Assert.Equal(-1, FindSectionOffset(omitted, MaxTracksSectionId));
        Assert.Equal(ReadSectionCount(omitted), ReadSectionCount(explicit16));

        // A non-default capacity adds exactly one 12-byte section header plus its 4-byte payload.
        Assert.Equal(ReadSectionCount(omitted) + 1, ReadSectionCount(explicit4));
        Assert.Equal(omitted.Length + SectionHeaderSize + sizeof(int), explicit4.Length);

        SimDefSet omittedSet = LoadRadarPack("sensors/radar.simdef", omitted);
        SimDefSet explicit16Set = LoadRadarPack("sensors/radar.simdef", explicit16);
        RadarDefinition omittedRadar = omittedSet.Radars["sensors/radar.simdef"];
        RadarDefinition explicit16Radar = explicit16Set.Radars["sensors/radar.simdef"];

        // Absent section 18 leaves the raw sentinel at 0 and resolves to the legacy capacity 16.
        Assert.Equal(0, omittedRadar.Tracker.MaxTracks);
        Assert.Equal(16, omittedRadar.Tracker.ResolveMaxTracks());
        // Explicit max_tracks: 16 emits no section, so its loaded representation is identical.
        Assert.Equal(0, explicit16Radar.Tracker.MaxTracks);
        Assert.Equal(16, explicit16Radar.Tracker.ResolveMaxTracks());
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("257")]
    [InlineData("16.5")]
    [InlineData("abc")]
    [InlineData("1e2")]
    [InlineData("+16")]
    [InlineData("256.0")]
    [InlineData("999999999999999999999")]
    public void RadarYamlRejectsInvalidMaxTracksValues(string rawMaxTracks)
    {
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(BuildRadarYamlRaw(rawMaxTracks)));
    }

    [Theory]
    [InlineData("  max_track: 8\n")]
    [InlineData("  maxTracks: 8\n")]
    [InlineData("  track_capacity: 8\n")]
    [InlineData("  init_m_extra: 2\n")]
    public void RadarYamlRejectsUnknownTrackerKeys(string extraTrackerYaml)
    {
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(BuildRadarYaml(trackerExtra: extraTrackerYaml)));
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(BuildRadarYaml(maxTracks: 8, trackerExtra: extraTrackerYaml)));
    }

    [Theory]
    [InlineData("truncated-header")]
    [InlineData("truncated-payload")]
    [InlineData("short-declared-payload")]
    [InlineData("empty-payload")]
    [InlineData("short-payload")]
    [InlineData("oversized-payload")]
    [InlineData("duplicate-section-18")]
    [InlineData("wrong-flags")]
    [InlineData("wrong-version")]
    [InlineData("encoded-0")]
    [InlineData("encoded-257")]
    [InlineData("encoded-negative")]
    [InlineData("encoded-int-min")]
    public void MalformedRadarMaxTracksBinaryPacksAreRejected(string mutation)
    {
        byte[] pack = BuildMalformedRadarPack(mutation);
        Assert.Throws<InvalidDataException>(() => LoadRadarPack("sensors/radar.simdef", pack));
    }

    [Theory]
    [InlineData(SimDefRole.Rwr)]
    [InlineData(SimDefRole.Airframe)]
    [InlineData(SimDefRole.Ordnance)]
    [InlineData(SimDefRole.Ballistic)]
    [InlineData(SimDefRole.EwPod)]
    [InlineData(SimDefRole.Atmosphere)]
    public void RadarMaxTracksSectionWithNonRadarRoleIsRejected(SimDefRole role)
    {
        byte[] pack = ConfigBaker.Bake(BuildRadarYaml(4));
        Assert.True(FindSectionOffset(pack, MaxTracksSectionId) >= HeaderSize);
        BinaryPrimitives.WriteUInt16LittleEndian(pack.AsSpan(12), (ushort)role);
        Assert.Throws<InvalidDataException>(() => LoadRadarPack("sensors/radar.simdef", pack));
    }

    [Theory]
    [InlineData("rwr")]
    [InlineData("airframe")]
    [InlineData("ordnance")]
    [InlineData("ballistic")]
    [InlineData("atmosphere")]
    public void ValidNonRadarPacksWithAppendedMaxTracksSectionAreRejected(string kind)
    {
        byte[] basePack = kind switch
        {
            "rwr" => ConfigBaker.Bake(RwrYaml),
            "airframe" => ConfigBaker.Bake(ReadSyntheticAirframeFixture()),
            "ordnance" => ConfigBaker.Bake(OrdnanceYaml),
            "ballistic" => ConfigBaker.Bake(ChaffYaml),
            "atmosphere" => ConfigBaker.Bake(ReadAirFixture()),
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };

        // The unmodified non-radar pack is valid on its own.
        SimDefSet baseline = SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>>
        {
            ["pack.simdef"] = basePack,
        });
        Assert.NotNull(baseline);

        byte[] mutated = AppendSection(basePack, MaxTracksSectionId, 0, 1, Int32Payload(4));
        var packs = new Dictionary<string, ReadOnlyMemory<byte>>
        {
            ["pack.simdef"] = mutated,
        };
        Assert.Throws<InvalidDataException>(() => SimDef.Load(packs));
    }

    [Fact]
    public void TrackerConfigSentinelAndRadarDefinitionValidation()
    {
        RadarDefinition baseline = LoadRadarPack("sensors/radar.simdef", ConfigBaker.Bake(BuildRadarYaml())).Radars["sensors/radar.simdef"];
        TrackerConfig valid = baseline.Tracker;
        Assert.Equal(0, valid.MaxTracks);
        Assert.Equal(16, valid.ResolveMaxTracks());
        Assert.Equal(16, default(TrackerConfig).ResolveMaxTracks());

        // Raw 0 is the C# legacy/default sentinel and is accepted by RadarDefinition.
        TrackerConfig sentinel = valid with { MaxTracks = 0 };
        Assert.Equal(16, sentinel.ResolveMaxTracks());
        var fromSentinel = new RadarDefinition(baseline.Aperture, baseline.Waveform, baseline.Receiver, sentinel);
        Assert.Equal(0, fromSentinel.Tracker.MaxTracks);
        Assert.Equal(16, fromSentinel.Tracker.ResolveMaxTracks());

        // Boundary raw capacities 1 and 256 are valid.
        TrackerConfig one = valid with { MaxTracks = 1 };
        TrackerConfig max = valid with { MaxTracks = TrackerAndFusion.MaxTracks };
        var oneRadar = new RadarDefinition(baseline.Aperture, baseline.Waveform, baseline.Receiver, one);
        var maxRadar = new RadarDefinition(baseline.Aperture, baseline.Waveform, baseline.Receiver, max);
        Assert.Equal(1, oneRadar.Tracker.ResolveMaxTracks());
        Assert.Equal(256, maxRadar.Tracker.ResolveMaxTracks());
        Assert.Equal(256, TrackerAndFusion.MaxTracks);

        int[] invalidCapacities = [int.MinValue, -256, -1, 257, 1024, int.MaxValue];
        for (int i = 0; i < invalidCapacities.Length; i++)
        {
            int bad = invalidCapacities[i];
            TrackerConfig invalid = valid with { MaxTracks = bad };
            Assert.Throws<ArgumentOutOfRangeException>(() =>
                new RadarDefinition(baseline.Aperture, baseline.Waveform, baseline.Receiver, invalid));
        }
    }

    [Theory]
    [InlineData(1, 3, 8, 0)]
    [InlineData(4, 8, 16, 0)]
    [InlineData(128, 24, 40, 256)]
    public void RadarTrackCapacityIsEnforcedInSimWorld(int capacity, int targetCount, int entityCapacity, int trackPoolCapacity)
    {
        SimDefSet assets = LoadAssets(capacity);
        SimWorld world = trackPoolCapacity == 0
            ? SimWorld.CreateMultiBody(Dt, 404UL, entityCapacity, 512, assets.ConfigSetHash)
            : SimWorld.CreateMultiBody(Dt, 404UL, entityCapacity, 512, assets.ConfigSetHash, trackPoolCapacity: trackPoolCapacity);
        EntityHandle radar = SpawnRadar(world, assets, capacity);
        EntityHandle[] targets = SpawnTargets(world, assets, targetCount);
        Assert.Equal(targetCount, targets.Length);
        Assert.Equal(capacity, world.GetRadarTrackCapacity(radar));

        int expectedFirm = Math.Min(capacity, targetCount);
        TrackSlot[] buffer = new TrackSlot[capacity];
        int active = 0;
        int firm = 0;
        int warmTicks = 0;
        for (; warmTicks < 120; warmTicks++)
        {
            SimWorld.AdvanceSteps(ref world, default, 1, Dt);
            active = world.GetActiveRadarTracks(radar, buffer.AsSpan(0, capacity));
            firm = 0;
            for (int i = 0; i < active; i++)
            {
                if (buffer[i].State == TrackLifecycleState.Dropped)
                {
                    throw new InvalidOperationException("GetActiveRadarTracks returned a Dropped track.");
                }

                if (buffer[i].State == TrackLifecycleState.Firm)
                {
                    firm++;
                }
            }

            Assert.True(active <= capacity, $"Radar capacity {capacity} exceeded: {active} active tracks at tick {world.Tick}.");
            if (firm >= expectedFirm && active >= expectedFirm)
            {
                break;
            }
        }

        Assert.True(warmTicks < 120, $"Radar capacity {capacity} did not reach {expectedFirm} firm tracks in 120 ticks (firm={firm}, active={active}).");
        Assert.Equal(capacity, world.GetRadarTrackCapacity(radar));
        Assert.True(active <= capacity, $"Radar capacity {capacity} exceeded: {active} active tracks.");
        Assert.True(firm >= expectedFirm, $"Expected at least {expectedFirm} firm tracks for capacity {capacity}, got {firm}.");
        Assert.True(firm <= capacity, $"Expected at most {capacity} firm tracks, got {firm}.");
        Assert.InRange(active, expectedFirm, capacity);

        if (capacity < targetCount)
        {
            // More targets in the main beam than slots: every slot is occupied by a firm track.
            Assert.Equal(capacity, active);
            Assert.Equal(capacity, firm);
        }
        else
        {
            // Capacity above the legacy 16: every target is tracked simultaneously as a firm track.
            Assert.True(active >= targetCount, $"Expected at least {targetCount} active tracks, got {active}.");
            Assert.True(firm >= targetCount, $"Expected at least {targetCount} firm tracks, got {firm}.");
            Assert.True(firm > 16, $"Expected more than the legacy 16 firm tracks, got {firm}.");
        }
    }

    [Fact]
    public void NonRadarEntitiesConsumeNoTrackSlotsAndWorldStillSnapshots()
    {
        SimDefSet assets = LoadAssets(8);
        SimWorld world = SimWorld.CreateMultiBody(Dt, 606UL, 32, 512, assets.ConfigSetHash, trackPoolCapacity: 8);
        EntityHandle radar = SpawnRadar(world, assets, 8);
        Assert.Equal(8, world.GetRadarTrackCapacity(radar));
        Assert.Equal(8, world.TrackPoolCapacity);

        // 12 radar-less airframes and 12 chaff clouds (8 spawned directly, 4 dispensed) share the world.
        EntityHandle[] targets = SpawnTargets(world, assets, 12);
        EntityHandle[] clouds = new EntityHandle[8];
        for (int i = 0; i < clouds.Length; i++)
        {
            clouds[i] = world.SpawnBallistic(
                assets,
                "chaff.simdef",
                "air.simdef",
                new BallisticState(new Vec3d(2500.0 + (40.0 * i), 20.0, 5000.0), new Vec3d(-120.0, 0.0, 0.0), 0.0, true, 1.0),
                faction: 2);
            Assert.True(world.Entities.IsAlive(clouds[i]));
        }

        int dispensed = world.DispenseChaff(assets, "chaff.simdef", "air.simdef", targets[0], out EntityHandle firstCloud, cloudCount: 4, releaseSpanS: 0.2);
        Assert.Equal(4, dispensed);
        Assert.True(world.Entities.IsAlive(firstCloud));
        Assert.Equal(25, CountOccupied(world));
        Assert.Equal(8, world.GetRadarTrackCapacity(radar));

        TrackSlot[] buffer = new TrackSlot[8];
        for (int i = 0; i < targets.Length; i++)
        {
            Assert.Equal(0, world.GetRadarTrackCapacity(targets[i]));
            Assert.Equal(0, world.GetActiveRadarTracks(targets[i], buffer.AsSpan(0, 8)));
        }

        for (int i = 0; i < clouds.Length; i++)
        {
            Assert.Equal(0, world.GetRadarTrackCapacity(clouds[i]));
            Assert.Equal(0, world.GetActiveRadarTracks(clouds[i], buffer.AsSpan(0, 8)));
        }

        // The dispensed burst is contiguous in index order: firstCloud..firstCloud+3 are all live chaff clouds.
        for (int i = 0; i < 4; i++)
        {
            EntityHandle cloud = EntityHandle.Create(firstCloud.Index + (uint)i, firstCloud.Generation);
            Assert.True(world.Entities.IsAlive(cloud));
            Assert.Equal(SimEntityKind.Ballistic, world.GetEntityKind(cloud));
            Assert.Equal(0, world.GetRadarTrackCapacity(cloud));
        }

        byte[] hashBefore = new byte[32];
        SimWorld.ComputeStateHash(in world, hashBefore);
        SimWorld.AdvanceSteps(ref world, default, 36, Dt);
        Assert.Equal(36UL, world.Tick);
        Assert.Equal(8, world.GetRadarTrackCapacity(radar));
        for (int i = 0; i < targets.Length; i++)
        {
            Assert.Equal(0, world.GetRadarTrackCapacity(targets[i]));
        }

        byte[] hashAfter = new byte[32];
        SimWorld.ComputeStateHash(in world, hashAfter);
        Assert.NotEqual(hashBefore, hashAfter);

        // Snapshot/hash works with the track pool exactly consumed by the single radar.
        SimSnapshot snapshot = SimWorld.CaptureSnapshot(in world);
        Assert.Equal(17u, snapshot.Header.SchemaVersion);
        Assert.Equal(36UL, snapshot.Header.Tick);
        SimWorld restored = SimWorld.CreateMultiBody(Dt, 0UL, 32, 512, assets.ConfigSetHash, trackPoolCapacity: 8);
        Assert.True(SimWorld.TryRestoreSnapshot(in snapshot, ref restored));
        Assert.Equal(8, restored.TrackPoolCapacity);
        Assert.Equal(8, restored.GetRadarTrackCapacity(radar));
        byte[] hashRestored = new byte[32];
        SimWorld.ComputeStateHash(in restored, hashRestored);
        Assert.Equal(hashAfter, hashRestored);
        Assert.Equal(25, CountOccupied(restored));
    }

    [Fact]
    public void FreedRadarTrackBlocksCoalesceAcrossDespawnOrdersAndCycles()
    {
        SimDefSet assets = LoadAssets(1, 8, 16);
        SimWorld world = SimWorld.CreateMultiBody(Dt, 707UL, 16, 64, assets.ConfigSetHash, trackPoolCapacity: 16);
        TrackSlot[] buffer = new TrackSlot[16];

        // pass 0: forward despawn (a then b); pass 1: reverse despawn (b then a).
        for (int pass = 0; pass < 2; pass++)
        {
            bool forward = pass == 0;
            for (int cycle = 0; cycle < 4; cycle++)
            {
                EntityHandle a = world.SpawnAirframe(assets, PlatformKey(8), "air.simdef", null, PlatformInit(), faction: 1);
                EntityHandle b = world.SpawnAirframe(assets, PlatformKey(8), "air.simdef", null, PlatformInit(), faction: 1);
                Assert.True(world.Entities.IsAlive(a));
                Assert.True(world.Entities.IsAlive(b));
                Assert.Equal(8, world.GetRadarTrackCapacity(a));
                Assert.Equal(8, world.GetRadarTrackCapacity(b));

                // With the pool fully reserved by two 8-track radars, non-radar spawns still succeed at zero slots.
                EntityHandle target = world.SpawnAirframe(assets, "target.simdef", "air.simdef", null, TargetInit(cycle, 8), faction: 2);
                EntityHandle cloud = world.SpawnBallistic(
                    assets, "chaff.simdef", "air.simdef",
                    new BallisticState(new Vec3d(3000.0, 0.0, 5000.0), new Vec3d(-100.0, 0.0, 0.0), 0.0, true, 1.0), faction: 2);
                Assert.True(world.Entities.IsAlive(target));
                Assert.True(world.Entities.IsAlive(cloud));
                Assert.Equal(0, world.GetRadarTrackCapacity(target));
                Assert.Equal(0, world.GetRadarTrackCapacity(cloud));

                // No arena space remains for even a 1-track radar while both 8-track radars are live.
                Assert.Throws<InvalidOperationException>(() =>
                    world.SpawnAirframe(assets, PlatformKey(1), "air.simdef", null, PlatformInit(), faction: 1));
                Assert.True(world.Entities.IsAlive(a));
                Assert.True(world.Entities.IsAlive(b));
                Assert.Equal(8, world.GetRadarTrackCapacity(a));
                Assert.Equal(8, world.GetRadarTrackCapacity(b));

                if (forward)
                {
                    Assert.True(world.Despawn(a));
                    Assert.True(world.Despawn(b));
                }
                else
                {
                    Assert.True(world.Despawn(b));
                    Assert.True(world.Despawn(a));
                }

                Assert.False(world.Entities.IsAlive(a));
                Assert.False(world.Entities.IsAlive(b));
                Assert.Equal(0, world.GetRadarTrackCapacity(a));
                Assert.Equal(0, world.GetRadarTrackCapacity(b));
                Assert.Equal(0, world.GetActiveRadarTracks(a, buffer.AsSpan(0, 16)));
                Assert.Equal(0, world.GetActiveRadarTracks(b, buffer.AsSpan(0, 16)));

                // The two freed 8-slot blocks must coalesce into one contiguous 16-slot block.
                EntityHandle c = world.SpawnAirframe(assets, PlatformKey(16), "air.simdef", null, PlatformInit(), faction: 1);
                Assert.True(world.Entities.IsAlive(c));
                Assert.Equal(16, world.GetRadarTrackCapacity(c));
                Assert.Equal(0, world.GetActiveRadarTracks(c, buffer.AsSpan(0, 16)));

                // Non-radar spawns still consume no arena slots while the 16-track radar owns the whole pool.
                EntityHandle target2 = world.SpawnAirframe(assets, "target.simdef", "air.simdef", null, TargetInit(cycle + 1, 8), faction: 2);
                Assert.True(world.Entities.IsAlive(target2));
                Assert.Equal(0, world.GetRadarTrackCapacity(target2));
                Assert.Throws<InvalidOperationException>(() =>
                    world.SpawnAirframe(assets, PlatformKey(1), "air.simdef", null, PlatformInit(), faction: 1));
                Assert.True(world.Entities.IsAlive(c));
                Assert.Equal(16, world.GetRadarTrackCapacity(c));

                Assert.True(world.Despawn(c));
                Assert.True(world.Despawn(target));
                Assert.True(world.Despawn(cloud));
                Assert.True(world.Despawn(target2));
                Assert.Equal(0, world.GetRadarTrackCapacity(c));
                Assert.Equal(0, CountOccupied(world));
            }
        }

        // Partial free: free only the first 8-track block, reuse it for a third 8-track radar,
        // then free the remaining pairs so a 16-track request can only succeed with coalescing.
        EntityHandle x = world.SpawnAirframe(assets, PlatformKey(8), "air.simdef", null, PlatformInit(), faction: 1);
        EntityHandle y = world.SpawnAirframe(assets, PlatformKey(8), "air.simdef", null, PlatformInit(), faction: 1);
        Assert.Equal(8, world.GetRadarTrackCapacity(x));
        Assert.Equal(8, world.GetRadarTrackCapacity(y));
        Assert.True(world.Despawn(x));

        EntityHandle z = world.SpawnAirframe(assets, PlatformKey(8), "air.simdef", null, PlatformInit(), faction: 1);
        Assert.True(world.Entities.IsAlive(z));
        Assert.Equal(8, world.GetRadarTrackCapacity(z));
        Assert.Equal(0, world.GetActiveRadarTracks(z, buffer.AsSpan(0, 8)));
        Assert.Equal(8, world.GetRadarTrackCapacity(y));
        Assert.True(world.Despawn(y));
        Assert.True(world.Despawn(z));

        EntityHandle w = world.SpawnAirframe(assets, PlatformKey(16), "air.simdef", null, PlatformInit(), faction: 1);
        Assert.True(world.Entities.IsAlive(w));
        Assert.Equal(16, world.GetRadarTrackCapacity(w));
        Assert.Equal(0, world.GetActiveRadarTracks(w, buffer.AsSpan(0, 16)));
        Assert.True(world.Despawn(w));
        Assert.Equal(0, CountOccupied(world));
    }

    [Fact]
    public void StateHashCoversTrackArenaPlacementAndFreeBlockLayout()
    {
        const int entityCapacity = 6;
        const int eventCapacity = 32;
        const int poolCapacity = 20;
        SimDefSet assets = LoadAssets(8, 12);

        EntityHandle Spawn8(SimWorld target) =>
            target.SpawnAirframe(assets, PlatformKey(8), "air.simdef", null, PlatformInit(), faction: 1);

        // Both histories end with live radars in slots 0 and 1 at generations 3 and 2,
        // no active tracks, and the same free block [16, 20). Only the two radar track
        // offsets differ: swapped has slot 0 at offset 8 and slot 1 at offset 0.
        SimWorld swapped = SimWorld.CreateMultiBody(Dt, 909UL, entityCapacity, eventCapacity, assets.ConfigSetHash, trackPoolCapacity: poolCapacity);
        EntityHandle swappedA = Spawn8(swapped);
        EntityHandle swappedB = Spawn8(swapped);
        Assert.Equal((uint)0, swappedA.Index);
        Assert.Equal((uint)1, swappedB.Index);
        Assert.True(swapped.Despawn(swappedA));
        EntityHandle dummy = swapped.SpawnAirframe(assets, "target.simdef", "air.simdef", null, TargetInit(0, 1), faction: 2);
        Assert.Equal((uint)0, dummy.Index);
        Assert.Equal(2u, dummy.Generation);
        Assert.True(swapped.Despawn(swappedB));
        EntityHandle swappedB2 = Spawn8(swapped);
        Assert.Equal((uint)1, swappedB2.Index);
        Assert.Equal(2u, swappedB2.Generation);
        Assert.True(swapped.Despawn(dummy));
        EntityHandle swappedA2 = Spawn8(swapped);
        Assert.Equal((uint)0, swappedA2.Index);
        Assert.Equal(3u, swappedA2.Generation);

        SimWorld canonical = SimWorld.CreateMultiBody(Dt, 909UL, entityCapacity, eventCapacity, assets.ConfigSetHash, trackPoolCapacity: poolCapacity);
        EntityHandle canonicalA = Spawn8(canonical);
        EntityHandle canonicalB = Spawn8(canonical);
        Assert.Equal((uint)0, canonicalA.Index);
        Assert.Equal((uint)1, canonicalB.Index);
        Assert.True(canonical.Despawn(canonicalB));
        EntityHandle canonicalB2 = Spawn8(canonical);
        Assert.Equal((uint)1, canonicalB2.Index);
        Assert.Equal(2u, canonicalB2.Generation);
        Assert.True(canonical.Despawn(canonicalA));
        EntityHandle canonicalA2 = Spawn8(canonical);
        Assert.Equal((uint)0, canonicalA2.Index);
        Assert.Equal(2u, canonicalA2.Generation);
        Assert.True(canonical.Despawn(canonicalA2));
        EntityHandle canonicalA3 = Spawn8(canonical);
        Assert.Equal((uint)0, canonicalA3.Index);
        Assert.Equal(3u, canonicalA3.Generation);

        // Identical occupied slots, generations, radar definitions, empty track slices and free blocks.
        Assert.Equal(2, CountOccupied(swapped));
        Assert.Equal(2, CountOccupied(canonical));
        Assert.Equal(swapped.Entities.Generations[0], canonical.Entities.Generations[0]);
        Assert.Equal(swapped.Entities.Generations[1], canonical.Entities.Generations[1]);
        Assert.Equal(3u, swapped.Entities.Generations[0]);
        Assert.Equal(2u, swapped.Entities.Generations[1]);
        Assert.Equal(8, swapped.GetRadarTrackCapacity(swappedA2));
        Assert.Equal(8, swapped.GetRadarTrackCapacity(swappedB2));
        Assert.Equal(8, canonical.GetRadarTrackCapacity(canonicalA3));
        Assert.Equal(8, canonical.GetRadarTrackCapacity(canonicalB2));
        TrackSlot[] probe = new TrackSlot[8];
        Assert.Equal(0, swapped.GetActiveRadarTracks(swappedA2, probe));
        Assert.Equal(0, swapped.GetActiveRadarTracks(swappedB2, probe));
        Assert.Equal(0, canonical.GetActiveRadarTracks(canonicalA3, probe));
        Assert.Equal(0, canonical.GetActiveRadarTracks(canonicalB2, probe));

        byte[] swappedHash = new byte[32];
        byte[] canonicalHash = new byte[32];
        SimWorld.ComputeStateHash(in swapped, swappedHash);
        SimWorld.ComputeStateHash(in canonical, canonicalHash);
        Assert.NotEqual(swappedHash, canonicalHash);

        // First-fit placement changes future allocation: freeing slot 0 in the swapped layout
        // yields a coalesced [8, 20) free block that accepts a 12-track radar, while the
        // canonical layout leaves only [0, 8) and [16, 20) and must reject it atomically.
        Assert.True(swapped.Despawn(swappedA2));
        EntityHandle twelve = swapped.SpawnAirframe(assets, PlatformKey(12), "air.simdef", null, PlatformInit(), faction: 1);
        Assert.Equal((uint)0, twelve.Index);
        Assert.Equal(12, swapped.GetRadarTrackCapacity(twelve));
        Assert.True(canonical.Despawn(canonicalA3));
        byte[] beforeFailure = new byte[32];
        byte[] afterFailure = new byte[32];
        SimWorld.ComputeStateHash(in canonical, beforeFailure);
        Assert.Throws<InvalidOperationException>(() =>
            canonical.SpawnAirframe(assets, PlatformKey(12), "air.simdef", null, PlatformInit(), faction: 1));
        SimWorld.ComputeStateHash(in canonical, afterFailure);
        Assert.Equal(beforeFailure, afterFailure);
        Assert.False(canonical.Entities.Occupied[0]);
        Assert.Equal(8, canonical.GetRadarTrackCapacity(canonicalB2));
    }

    [Fact]
    public void RadarSpawnFailureIsAtomicWhenTrackPoolIsExhausted()
    {
        SimDefSet assets = LoadAssets(1, 2, 4, 6);
        SimWorld world = SimWorld.CreateMultiBody(Dt, 808UL, 16, 64, assets.ConfigSetHash, trackPoolCapacity: 8);
        EntityHandle radar6 = world.SpawnAirframe(assets, PlatformKey(6), "air.simdef", null, PlatformInit(), faction: 1);
        world.SetRadarCommand(radar6, new RadarCommand { PowerOn = true, Mode = RfRadarMode.Stt });
        SimWorld.AdvanceSteps(ref world, default, 5, Dt);

        Assert.True(world.Entities.IsAlive(radar6));
        Assert.Equal(6, world.GetRadarTrackCapacity(radar6));
        Assert.Equal(1, CountOccupied(world));
        Assert.False(world.Entities.Occupied[1]);
        uint generationAtIndex1 = world.Entities.Generations[1];

        byte[] hashBefore = new byte[32];
        byte[] hashAfter = new byte[32];
        SimWorld.ComputeStateHash(in world, hashBefore);
        ulong tickBefore = world.Tick;

        // 6 reserved + 4 requested > 8: the spawn must fail before touching entities, RNG, or arena state.
        Assert.Throws<InvalidOperationException>(() =>
            world.SpawnAirframe(assets, PlatformKey(4), "air.simdef", null, PlatformInit(), faction: 1));

        SimWorld.ComputeStateHash(in world, hashAfter);
        Assert.Equal(hashBefore, hashAfter);
        Assert.Equal(1, CountOccupied(world));
        Assert.Equal(tickBefore, world.Tick);
        Assert.True(world.Entities.IsAlive(radar6));
        Assert.Equal(6, world.GetRadarTrackCapacity(radar6));
        Assert.False(world.Entities.Occupied[1]);
        Assert.Equal(generationAtIndex1, world.Entities.Generations[1]);

        EntityHandle attempted = EntityHandle.Create(1, generationAtIndex1);
        Assert.False(world.Entities.IsAlive(attempted));
        Assert.Equal(SimEntityKind.None, world.GetEntityKind(attempted));
        Assert.Equal(0, world.GetRadarTrackCapacity(attempted));
        TrackSlot[] buffer = new TrackSlot[8];
        Assert.Equal(0, world.GetActiveRadarTracks(attempted, buffer.AsSpan(0, 8)));

        // The untouched entity slot is usable by a non-radar spawn and carries the original generation.
        EntityHandle target = world.SpawnAirframe(assets, "target.simdef", "air.simdef", null, TargetInit(0, 1), faction: 2);
        Assert.True(world.Entities.IsAlive(target));
        Assert.Equal(1u, target.Index);
        Assert.Equal(generationAtIndex1, target.Generation);
        Assert.Equal(SimEntityKind.Airframe, world.GetEntityKind(target));
        Assert.Equal(0, world.GetRadarTrackCapacity(target));
        Assert.Equal(2, CountOccupied(world));

        // The remaining 2 pool slots fit a 2-track radar exactly.
        EntityHandle radar2 = world.SpawnAirframe(assets, PlatformKey(2), "air.simdef", null, PlatformInit(), faction: 1);
        Assert.True(world.Entities.IsAlive(radar2));
        Assert.Equal(2u, radar2.Index);
        Assert.Equal(2, world.GetRadarTrackCapacity(radar2));
        Assert.Equal(3, CountOccupied(world));

        // Pool is now exactly full (6 + 2 = 8); a 1-track radar fails atomically with an entity slot still free.
        Assert.False(world.Entities.Occupied[3]);
        uint generationAtIndex3 = world.Entities.Generations[3];
        SimWorld.ComputeStateHash(in world, hashBefore);
        Assert.Throws<InvalidOperationException>(() =>
            world.SpawnAirframe(assets, PlatformKey(1), "air.simdef", null, PlatformInit(), faction: 1));
        SimWorld.ComputeStateHash(in world, hashAfter);
        Assert.Equal(hashBefore, hashAfter);
        Assert.Equal(3, CountOccupied(world));
        Assert.False(world.Entities.Occupied[3]);
        Assert.Equal(generationAtIndex3, world.Entities.Generations[3]);
        Assert.Equal(6, world.GetRadarTrackCapacity(radar6));
        Assert.Equal(2, world.GetRadarTrackCapacity(radar2));
        Assert.True(world.Entities.IsAlive(radar6));
        Assert.True(world.Entities.IsAlive(radar2));
        Assert.True(world.Entities.IsAlive(target));
    }

    [Fact]
    public void ZeroCapacityTrackPoolRejectsRadarSpawnAtomicallyButAllowsNonRadar()
    {
        SimDefSet assets = LoadAssets(1, 8);
        SimWorld world = SimWorld.CreateMultiBody(Dt, 909UL, 8, 64, assets.ConfigSetHash, trackPoolCapacity: 0);
        Assert.Equal(0, world.TrackPoolCapacity);

        byte[] hashBefore = new byte[32];
        byte[] hashAfter = new byte[32];
        SimWorld.ComputeStateHash(in world, hashBefore);

        Assert.Throws<InvalidOperationException>(() =>
            world.SpawnAirframe(assets, PlatformKey(1), "air.simdef", null, PlatformInit(), faction: 1));
        Assert.Throws<InvalidOperationException>(() =>
            world.SpawnAirframe(assets, PlatformKey(8), "air.simdef", null, PlatformInit(), faction: 1));

        SimWorld.ComputeStateHash(in world, hashAfter);
        Assert.Equal(hashBefore, hashAfter);
        Assert.Equal(0, CountOccupied(world));
        Assert.Equal(0UL, world.Tick);
        Assert.False(world.Entities.Occupied[0]);
        Assert.Equal(1u, world.Entities.Generations[0]);
        EntityHandle candidate = EntityHandle.Create(0, 1);
        Assert.False(world.Entities.IsAlive(candidate));
        Assert.Equal(SimEntityKind.None, world.GetEntityKind(candidate));
        Assert.Equal(0, world.GetRadarTrackCapacity(candidate));
        Assert.Equal(0, world.GetRadarTrackCapacity(default));

        // Non-radar entities still spawn at index 0 and consume no track slots.
        EntityHandle target = world.SpawnAirframe(assets, "target.simdef", "air.simdef", null, TargetInit(0, 3), faction: 2);
        Assert.True(world.Entities.IsAlive(target));
        Assert.Equal(0u, target.Index);
        Assert.Equal(1u, target.Generation);
        Assert.Equal(SimEntityKind.Airframe, world.GetEntityKind(target));
        Assert.Equal(0, world.GetRadarTrackCapacity(target));

        EntityHandle cloud = world.SpawnBallistic(
            assets, "chaff.simdef", "air.simdef",
            new BallisticState(new Vec3d(3000.0, 0.0, 5000.0), new Vec3d(-100.0, 0.0, 0.0), 0.0, true, 1.0), faction: 2);
        Assert.True(world.Entities.IsAlive(cloud));
        Assert.Equal(SimEntityKind.Ballistic, world.GetEntityKind(cloud));
        Assert.Equal(0, world.GetRadarTrackCapacity(cloud));
        Assert.Equal(2, CountOccupied(world));

        // A radar still cannot spawn with non-radar entities present and a free entity slot available.
        SimWorld.ComputeStateHash(in world, hashBefore);
        Assert.Throws<InvalidOperationException>(() =>
            world.SpawnAirframe(assets, PlatformKey(8), "air.simdef", null, PlatformInit(), faction: 1));
        SimWorld.ComputeStateHash(in world, hashAfter);
        Assert.Equal(hashBefore, hashAfter);
        Assert.Equal(2, CountOccupied(world));
        Assert.True(world.Entities.IsAlive(target));
        Assert.True(world.Entities.IsAlive(cloud));

        // The world advances normally without any track pool capacity.
        SimWorld.AdvanceSteps(ref world, default, 12, Dt);
        Assert.Equal(12UL, world.Tick);
        Assert.Equal(2, CountOccupied(world));
        Assert.Equal(0, world.GetRadarTrackCapacity(target));
        Assert.Equal(0, world.GetRadarTrackCapacity(cloud));
        Assert.Equal(0, world.TrackPoolCapacity);
        SimWorld.ComputeStateHash(in world, hashAfter);
        Assert.NotEqual(hashBefore, hashAfter);
    }

    [Fact]
    public void CreateMultiBodyTrackPoolCapacityBoundsAndDefaults()
    {
        Assert.Equal(262144, SimWorld.MaxTrackPoolCapacity);
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            SimWorld.CreateMultiBody(Dt, 1UL, 8, 16, 0UL, trackPoolCapacity: -1));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            SimWorld.CreateMultiBody(Dt, 1UL, 8, 16, 0UL, trackPoolCapacity: SimWorld.MaxTrackPoolCapacity + 1));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            SimWorld.CreateMultiBody(Dt, 1UL, 8, 16, 0UL, trackPoolCapacity: int.MaxValue));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            SimWorld.CreateMultiBody(Dt, 1UL, 8, 16, 0UL, trackPoolCapacity: int.MinValue));

        // Default max(entityCapacity*16, 256) above MaxTrackPoolCapacity requires an explicit pool.
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            SimWorld.CreateMultiBody(Dt, 1UL, 16400, 16, 0UL));

        SimWorld zero = SimWorld.CreateMultiBody(Dt, 1UL, 8, 16, 0UL, trackPoolCapacity: 0);
        Assert.Equal(0, zero.TrackPoolCapacity);
        Assert.True(zero.IsMultiBody);
        SimWorld explicitSmall = SimWorld.CreateMultiBody(Dt, 1UL, 8, 16, 0UL, trackPoolCapacity: 1);
        Assert.Equal(1, explicitSmall.TrackPoolCapacity);

        SimWorld defaultSmall = SimWorld.CreateMultiBody(Dt, 1UL, 8, 16, 0UL);
        Assert.Equal(256, defaultSmall.TrackPoolCapacity);
        SimWorld defaultThreshold = SimWorld.CreateMultiBody(Dt, 1UL, 16, 16, 0UL);
        Assert.Equal(256, defaultThreshold.TrackPoolCapacity);
        SimWorld defaultLarge = SimWorld.CreateMultiBody(Dt, 1UL, 40, 16, 0UL);
        Assert.Equal(640, defaultLarge.TrackPoolCapacity);
    }

    [Fact]
    public void DefaultTrackPoolSizingReservesConfiguredRadarCapacities()
    {
        SimDefSet assets = LoadAssets(1, 128, 256);

        // entityCapacity 3: default max(3*16, 256) = 256, exactly two 128-track radars.
        SimWorld small = SimWorld.CreateMultiBody(Dt, 1001UL, 3, 64, assets.ConfigSetHash);
        Assert.Equal(256, small.TrackPoolCapacity);
        EntityHandle s1 = small.SpawnAirframe(assets, PlatformKey(128), "air.simdef", null, PlatformInit(), faction: 1);
        EntityHandle s2 = small.SpawnAirframe(assets, PlatformKey(128), "air.simdef", null, PlatformInit(), faction: 1);
        Assert.Equal(128, small.GetRadarTrackCapacity(s1));
        Assert.Equal(128, small.GetRadarTrackCapacity(s2));

        byte[] hashBefore = new byte[32];
        byte[] hashAfter = new byte[32];
        SimWorld.ComputeStateHash(in small, hashBefore);
        Assert.Throws<InvalidOperationException>(() =>
            small.SpawnAirframe(assets, PlatformKey(1), "air.simdef", null, PlatformInit(), faction: 1));
        SimWorld.ComputeStateHash(in small, hashAfter);
        Assert.Equal(hashBefore, hashAfter);
        Assert.Equal(2, CountOccupied(small));
        Assert.False(small.Entities.Occupied[2]);
        Assert.True(small.Entities.IsAlive(s1));
        Assert.True(small.Entities.IsAlive(s2));
        Assert.Equal(128, small.GetRadarTrackCapacity(s1));
        Assert.Equal(128, small.GetRadarTrackCapacity(s2));

        EntityHandle sTarget = small.SpawnAirframe(assets, "target.simdef", "air.simdef", null, TargetInit(0, 1), faction: 2);
        Assert.True(small.Entities.IsAlive(sTarget));
        Assert.Equal(2u, sTarget.Index);
        Assert.Equal(0, small.GetRadarTrackCapacity(sTarget));

        // entityCapacity 40: default max(40*16, 256) = 640, exactly 256 + 256 + 128 tracks.
        SimWorld large = SimWorld.CreateMultiBody(Dt, 1002UL, 40, 64, assets.ConfigSetHash);
        Assert.Equal(640, large.TrackPoolCapacity);
        EntityHandle l1 = large.SpawnAirframe(assets, PlatformKey(256), "air.simdef", null, PlatformInit(), faction: 1);
        EntityHandle l2 = large.SpawnAirframe(assets, PlatformKey(256), "air.simdef", null, PlatformInit(), faction: 1);
        EntityHandle l3 = large.SpawnAirframe(assets, PlatformKey(128), "air.simdef", null, PlatformInit(), faction: 1);
        Assert.Equal(256, large.GetRadarTrackCapacity(l1));
        Assert.Equal(256, large.GetRadarTrackCapacity(l2));
        Assert.Equal(128, large.GetRadarTrackCapacity(l3));

        SimWorld.ComputeStateHash(in large, hashBefore);
        Assert.Throws<InvalidOperationException>(() =>
            large.SpawnAirframe(assets, PlatformKey(1), "air.simdef", null, PlatformInit(), faction: 1));
        SimWorld.ComputeStateHash(in large, hashAfter);
        Assert.Equal(hashBefore, hashAfter);
        Assert.Equal(3, CountOccupied(large));
        Assert.False(large.Entities.Occupied[3]);
        Assert.True(large.Entities.IsAlive(l1));
        Assert.True(large.Entities.IsAlive(l2));
        Assert.True(large.Entities.IsAlive(l3));

        EntityHandle lTarget = large.SpawnAirframe(assets, "target.simdef", "air.simdef", null, TargetInit(0, 1), faction: 2);
        Assert.True(large.Entities.IsAlive(lTarget));
        Assert.Equal(3u, lTarget.Index);
        Assert.Equal(0, large.GetRadarTrackCapacity(lTarget));
    }

    [Fact]
    public void SnapshotRestoreAndScratchClonePreservePooledTracks()
    {
        const int entityCapacity = 32;
        const int eventCapacity = 128;
        const int poolCapacity = 160; // non-default: entityCapacity * 16 = 512
        SimDefSet assets = LoadAssets(1, 4, 64);
        SimWorld world = SimWorld.CreateMultiBody(Dt, 1101UL, entityCapacity, eventCapacity, assets.ConfigSetHash, trackPoolCapacity: poolCapacity);
        Assert.Equal(poolCapacity, world.TrackPoolCapacity);

        EntityHandle radar1 = SpawnRadar(world, assets, 1);
        EntityHandle radar4 = SpawnRadar(world, assets, 4);
        EntityHandle radar64 = SpawnRadar(world, assets, 64);
        EntityHandle[] targets = SpawnTargets(world, assets, 21);
        Assert.Equal(21, targets.Length);
        Assert.Equal(24, CountOccupied(world));
        Assert.Equal(1, world.GetRadarTrackCapacity(radar1));
        Assert.Equal(4, world.GetRadarTrackCapacity(radar4));
        Assert.Equal(64, world.GetRadarTrackCapacity(radar64));

        SimWorld.AdvanceSteps(ref world, default, 40, Dt);
        Assert.Equal(40UL, world.Tick);
        TrackSlot[] buffer = new TrackSlot[64];
        (int active1, int firm1) = ReadTrackStats(world, radar1, buffer);
        (int active4, int firm4) = ReadTrackStats(world, radar4, buffer);
        (int active64, int firm64) = ReadTrackStats(world, radar64, buffer);
        Assert.Equal(1, active1);
        Assert.Equal(1, firm1);
        Assert.Equal(4, active4);
        Assert.Equal(4, firm4);
        Assert.InRange(active64, 16, 64);
        Assert.True(firm64 >= 16, $"Expected the 64-track radar to hold at least 16 firm tracks mid-engagement, got {firm64}.");

        SimSnapshot snapshot = SimWorld.CaptureSnapshot(in world);
        Assert.Equal(17u, snapshot.Header.SchemaVersion);
        Assert.Equal(40UL, snapshot.Header.Tick);
        Assert.Equal(world.ConfigSetHash, snapshot.Header.ConfigSetHash);

        // Compatible destination: same entity/event capacity and the same explicit pool capacity.
        SimWorld restored = SimWorld.CreateMultiBody(Dt, 9999UL, entityCapacity, eventCapacity, assets.ConfigSetHash, trackPoolCapacity: poolCapacity);
        Assert.True(SimWorld.TryRestoreSnapshot(in snapshot, ref restored));
        Assert.Equal(poolCapacity, restored.TrackPoolCapacity);
        Assert.Equal(40UL, restored.Tick);
        Assert.Equal(24, CountOccupied(restored));
        Assert.Equal(1, restored.GetRadarTrackCapacity(radar1));
        Assert.Equal(4, restored.GetRadarTrackCapacity(radar4));
        Assert.Equal(64, restored.GetRadarTrackCapacity(radar64));

        // A different pool capacity (explicit+1 or default) is incompatible and remains untouched.
        SimWorld mismatched = SimWorld.CreateMultiBody(Dt, 9998UL, entityCapacity, eventCapacity, assets.ConfigSetHash, trackPoolCapacity: poolCapacity + 1);
        Assert.False(SimWorld.TryRestoreSnapshot(in snapshot, ref mismatched));
        Assert.Equal(0UL, mismatched.Tick);
        Assert.Equal(0, CountOccupied(mismatched));
        SimWorld defaultPool = SimWorld.CreateMultiBody(Dt, 9997UL, entityCapacity, eventCapacity, assets.ConfigSetHash);
        Assert.Equal(512, defaultPool.TrackPoolCapacity);
        Assert.False(SimWorld.TryRestoreSnapshot(in snapshot, ref defaultPool));
        Assert.Equal(0UL, defaultPool.Tick);
        Assert.Equal(0, CountOccupied(defaultPool));

        // Scratch clone with matching pool capacity: clone at tick 40, then advance original, restored and clone together.
        SimWorld scratch = SimWorld.CreateMultiBody(Dt, 0UL, entityCapacity, eventCapacity, assets.ConfigSetHash, trackPoolCapacity: poolCapacity);
        SimWorld.CloneForScratch(in world, ref scratch);
        Assert.Equal(poolCapacity, scratch.TrackPoolCapacity);
        Assert.Equal(40UL, scratch.Tick);

        SimWorld.AdvanceSteps(ref world, default, 36, Dt);
        SimWorld.AdvanceSteps(ref restored, default, 36, Dt);
        SimWorld.AdvanceSteps(ref scratch, default, 36, Dt);
        Assert.Equal(76UL, world.Tick);
        Assert.Equal(76UL, restored.Tick);
        Assert.Equal(76UL, scratch.Tick);

        byte[] hashWorld = new byte[32];
        byte[] hashRestored = new byte[32];
        byte[] hashScratch = new byte[32];
        SimWorld.ComputeStateHash(in world, hashWorld);
        SimWorld.ComputeStateHash(in restored, hashRestored);
        SimWorld.ComputeStateHash(in scratch, hashScratch);
        Assert.Equal(hashWorld, hashRestored);
        Assert.Equal(hashWorld, hashScratch);

        (int activeRestored1, int firmRestored1) = ReadTrackStats(restored, radar1, buffer);
        (int activeRestored4, int firmRestored4) = ReadTrackStats(restored, radar4, buffer);
        (int activeRestored64, int firmRestored64) = ReadTrackStats(restored, radar64, buffer);
        Assert.Equal(1, activeRestored1);
        Assert.Equal(1, firmRestored1);
        Assert.Equal(4, activeRestored4);
        Assert.Equal(4, firmRestored4);
        Assert.Equal(active64, activeRestored64);
        Assert.Equal(firm64, firmRestored64);
        Assert.True(activeRestored64 >= 16, $"Expected restored 64-track radar to keep tracking, got {activeRestored64} active tracks.");
    }

    [Fact]
    public void GetActiveRadarTracksCopiesUpToShortDestinationWithoutThrowing()
    {
        SimDefSet assets = LoadAssets(64);
        SimWorld world = SimWorld.CreateMultiBody(Dt, 1201UL, 20, 128, assets.ConfigSetHash, trackPoolCapacity: 64);
        EntityHandle radar = SpawnRadar(world, assets, 64);
        EntityHandle[] targets = SpawnTargets(world, assets, 12);
        Assert.Equal(64, world.GetRadarTrackCapacity(radar));

        TrackSlot[] full = new TrackSlot[64];
        int total = 0;
        int firm = 0;
        int warmTicks = 0;
        for (; warmTicks < 90; warmTicks++)
        {
            SimWorld.AdvanceSteps(ref world, default, 1, Dt);
            total = world.GetActiveRadarTracks(radar, full.AsSpan(0, 64));
            firm = 0;
            for (int i = 0; i < total; i++)
            {
                if (full[i].State == TrackLifecycleState.Firm)
                {
                    firm++;
                }
            }

            if (total >= 10 && firm >= 10)
            {
                break;
            }
        }

        Assert.True(warmTicks < 90, $"Expected 10+ active firm tracks on the 64-track radar, got total={total}, firm={firm}.");
        Assert.True(total >= 10);
        Assert.True(firm >= 10);
        for (int i = 0; i < total; i++)
        {
            Assert.NotEqual(TrackLifecycleState.Dropped, full[i].State);
        }

        // Empty destination never throws and writes nothing.
        Assert.Equal(0, world.GetActiveRadarTracks(radar, Span<TrackSlot>.Empty));

        // A short 2-slot destination copies exactly the first two active tracks.
        TrackSlot[] tiny = new TrackSlot[2];
        int n2 = world.GetActiveRadarTracks(radar, tiny.AsSpan(0, 2));
        Assert.InRange(n2, 0, 2);
        Assert.Equal(2, n2);
        Assert.Equal(full[0].TrackId, tiny[0].TrackId);
        Assert.Equal(full[1].TrackId, tiny[1].TrackId);
        Assert.Equal(full[0].LastTargetHint, tiny[0].LastTargetHint);
        Assert.Equal(full[1].LastTargetHint, tiny[1].LastTargetHint);

        // A larger 8-slot destination returns more tracks than the 2-slot one, still without throwing.
        TrackSlot[] medium = new TrackSlot[8];
        int n8 = world.GetActiveRadarTracks(radar, medium.AsSpan(0, 8));
        Assert.Equal(Math.Min(8, total), n8);
        Assert.True(n8 > n2, $"Expected the 8-slot destination to receive more tracks than the 2-slot one, got {n8} vs {n2}.");
        for (int i = 0; i < n8; i++)
        {
            Assert.Equal(full[i].TrackId, medium[i].TrackId);
            Assert.NotEqual(TrackLifecycleState.Dropped, medium[i].State);
        }

        // A destination larger than the radar's reserved capacity returns the full active set.
        TrackSlot[] big = new TrackSlot[128];
        int nBig = world.GetActiveRadarTracks(radar, big.AsSpan(0, 128));
        Assert.Equal(total, nBig);
        for (int i = 0; i < total; i++)
        {
            Assert.Equal(full[i].TrackId, big[i].TrackId);
        }

        // Invalid, non-radar and stale handles yield zero capacity and zero active tracks.
        Assert.Equal(0, world.GetRadarTrackCapacity(default));
        Assert.Equal(0, world.GetActiveRadarTracks(default, full.AsSpan(0, 64)));
        Assert.Equal(0, world.GetRadarTrackCapacity(targets[0]));
        Assert.Equal(0, world.GetActiveRadarTracks(targets[0], full.AsSpan(0, 64)));

        Assert.True(world.Despawn(radar));
        Assert.Equal(0, world.GetRadarTrackCapacity(radar));
        Assert.Equal(0, world.GetActiveRadarTracks(radar, full.AsSpan(0, 64)));
        Assert.Equal(0, world.GetRadarTrackCapacity(targets[0]));
    }

    [Fact]
    public void WarmedMixedCapacityWorldAdvanceWithSpawnDespawnIsZeroAllocation()
    {
        const int entityCapacity = 24;
        const int eventCapacity = 512;
        const int poolCapacity = 96;
        SimDefSet assets = LoadAssets(1, 4, 8, 16);
        SimWorld world = SimWorld.CreateMultiBody(Dt, 1301UL, entityCapacity, eventCapacity, assets.ConfigSetHash, trackPoolCapacity: poolCapacity);

        // Precompute all asset keys and heap buffers before the measured region: key formatting allocates.
        string platform1Key = PlatformKey(1);
        string platform4Key = PlatformKey(4);
        string platform8Key = PlatformKey(8);
        string platform16Key = PlatformKey(16);
        const string airKey = "air.simdef";
        const string targetKey = "target.simdef";
        const string chaffKey = "chaff.simdef";
        const string atmosphereKey = "air.simdef";
        TrackSlot[] tracks = new TrackSlot[16];

        EntityHandle radar1 = world.SpawnAirframe(assets, platform1Key, airKey, null, PlatformInit(), faction: 1);
        EntityHandle radar4 = world.SpawnAirframe(assets, platform4Key, airKey, null, PlatformInit(), faction: 1);
        EntityHandle radar8 = world.SpawnAirframe(assets, platform8Key, airKey, null, PlatformInit(), faction: 1);
        EntityHandle radar16 = world.SpawnAirframe(assets, platform16Key, airKey, null, PlatformInit(), faction: 1);
        world.SetRadarCommand(radar1, new RadarCommand { PowerOn = true, Mode = RfRadarMode.Stt });
        world.SetRadarCommand(radar4, new RadarCommand { PowerOn = true, Mode = RfRadarMode.Stt });
        world.SetRadarCommand(radar8, new RadarCommand { PowerOn = true, Mode = RfRadarMode.Stt });
        world.SetRadarCommand(radar16, new RadarCommand { PowerOn = true, Mode = RfRadarMode.Stt });
        EntityHandle[] targets = SpawnTargets(world, assets, 10);
        Assert.Equal(14, CountOccupied(world));
        SimWorld.AdvanceSteps(ref world, default, 30, Dt);

        // Warm identical spawn/advance/despawn code paths (including a freshly spawned radar emitting and tracking).
        EntityHandle warmRadar = world.SpawnAirframe(assets, platform8Key, airKey, null, PlatformInit(), faction: 1);
        world.SetRadarCommand(warmRadar, new RadarCommand { PowerOn = true, Mode = RfRadarMode.Stt });
        SimWorld.AdvanceSteps(ref world, default, 8, Dt);
        EntityHandle warmTarget = world.SpawnAirframe(assets, targetKey, airKey, null, TargetInit(11, 12), faction: 2);
        Assert.True(world.Despawn(warmRadar));
        Assert.True(world.Despawn(warmTarget));
        SimWorld.AdvanceSteps(ref world, default, 2, Dt);

        int gen0Before = GC.CollectionCount(0);
        long allocBefore = GC.GetAllocatedBytesForCurrentThread();

        // Measured region: spawn + command + capacity/active queries + AdvanceSteps + second spawn + despawn + respawn.
        EntityHandle spawnedRadar = world.SpawnAirframe(assets, platform8Key, airKey, null, PlatformInit(), faction: 1);
        world.SetRadarCommand(spawnedRadar, new RadarCommand { PowerOn = true, Mode = RfRadarMode.Stt });
        int capacitySpawned = world.GetRadarTrackCapacity(spawnedRadar);
        int activeSpawnedBefore = world.GetActiveRadarTracks(spawnedRadar, tracks.AsSpan(0, 8));
        SimWorld.AdvanceSteps(ref world, default, 8, Dt);
        int capacitySpawnedAfter = world.GetRadarTrackCapacity(spawnedRadar);
        int activeSpawnedAfter = world.GetActiveRadarTracks(spawnedRadar, tracks.AsSpan(0, 8));
        int capacityRadar1 = world.GetRadarTrackCapacity(radar1);
        int activeRadar1 = world.GetActiveRadarTracks(radar1, tracks.AsSpan(0, 1));
        int capacityRadar8 = world.GetRadarTrackCapacity(radar8);
        int activeRadar8 = world.GetActiveRadarTracks(radar8, tracks.AsSpan(0, 8));
        int capacityRadar16 = world.GetRadarTrackCapacity(radar16);
        int activeRadar16 = world.GetActiveRadarTracks(radar16, tracks.AsSpan(0, 16));
        EntityHandle spawnedTarget = world.SpawnAirframe(assets, targetKey, airKey, null, TargetInit(11, 12), faction: 2);
        EntityHandle spawnedCloud = world.SpawnBallistic(
            assets,
            chaffKey,
            atmosphereKey,
            new BallisticState(new Vec3d(2600.0, 30.0, 5000.0), new Vec3d(-120.0, 0.0, 0.0), 0.0, true, 1.0),
            faction: 2);
        bool despawnedRadar = world.Despawn(spawnedRadar);
        bool despawnedTarget = world.Despawn(spawnedTarget);
        bool despawnedCloud = world.Despawn(spawnedCloud);
        EntityHandle respawnedRadar = world.SpawnAirframe(assets, platform8Key, airKey, null, PlatformInit(), faction: 1);
        int capacityRespawned = world.GetRadarTrackCapacity(respawnedRadar);
        int activeRespawnedBefore = world.GetActiveRadarTracks(respawnedRadar, tracks.AsSpan(0, 8));
        SimWorld.AdvanceSteps(ref world, default, 4, Dt);
        bool despawnedRespawned = world.Despawn(respawnedRadar);
        int capacityRadar4 = world.GetRadarTrackCapacity(radar4);
        int capacityRadar8After = world.GetRadarTrackCapacity(radar8);

        long allocAfter = GC.GetAllocatedBytesForCurrentThread();
        int gen0After = GC.CollectionCount(0);

        // Assertions run after the measurement so xUnit failure-message formatting cannot perturb the counters.
        Assert.Equal(0L, allocAfter - allocBefore);
        Assert.Equal(gen0Before, gen0After);

        Assert.Equal(8, capacitySpawned);
        Assert.Equal(8, capacitySpawnedAfter);
        Assert.Equal(8, capacityRespawned);
        Assert.Equal(16, capacityRadar16);
        Assert.Equal(8, capacityRadar8);
        Assert.Equal(8, capacityRadar8After);
        Assert.Equal(4, capacityRadar4);
        Assert.Equal(1, capacityRadar1);
        Assert.Equal(0, activeSpawnedBefore);
        Assert.True(activeSpawnedAfter >= 1, $"Expected the newly spawned 8-track radar to acquire firm tracks, got {activeSpawnedAfter} active before despawn.");
        Assert.InRange(activeRadar1, 1, 1);
        Assert.InRange(activeRadar8, 1, 8);
        Assert.InRange(activeRadar16, 1, 16);
        Assert.True(activeRadar16 >= 8, $"Expected the 16-track radar to track many targets, got {activeRadar16} active tracks.");
        Assert.Equal(0, activeRespawnedBefore);
        Assert.True(despawnedRadar);
        Assert.True(despawnedTarget);
        Assert.True(despawnedCloud);
        Assert.True(despawnedRespawned);
        Assert.Equal(14, CountOccupied(world));
        Assert.True(world.Entities.IsAlive(radar1));
        Assert.True(world.Entities.IsAlive(radar4));
        Assert.True(world.Entities.IsAlive(radar8));
        Assert.True(world.Entities.IsAlive(radar16));
        for (int i = 0; i < targets.Length; i++)
        {
            Assert.True(world.Entities.IsAlive(targets[i]));
        }

        Assert.Equal(poolCapacity, world.TrackPoolCapacity);
    }

    private static SimDefSet LoadAssets(params int[] radarCapacities)
    {
        string airYaml = ReadAirFixture();
        string basePlane = ReadSyntheticAirframeFixture();
        var packs = new Dictionary<string, ReadOnlyMemory<byte>>
        {
            ["air.simdef"] = ConfigBaker.Bake(airYaml),
            ["target.simdef"] = ConfigBaker.Bake(BuildTargetYaml(basePlane)),
            ["chaff.simdef"] = ConfigBaker.Bake(ChaffYaml),
        };
        for (int i = 0; i < radarCapacities.Length; i++)
        {
            int capacity = radarCapacities[i];
            string radarKey = RadarKey(capacity);
            if (packs.ContainsKey(radarKey))
            {
                continue;
            }

            packs[radarKey] = ConfigBaker.Bake(BuildRadarYaml(capacity));
            packs[PlatformKey(capacity)] = ConfigBaker.Bake(BuildPlatformYaml(basePlane, capacity));
        }

        SimDefSet set = SimDef.Load(packs);
        set.VerifySensorMounts();
        return set;
    }

    private static SimDefSet LoadRadarPack(string key, byte[] pack) =>
        SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>>
        {
            [key] = pack,
        });

    private static byte[] BuildMalformedRadarPack(string mutation)
    {
        byte[] baseline = ConfigBaker.Bake(BuildRadarYaml());
        switch (mutation)
        {
            case "truncated-header":
                {
                    byte[] pack = ConfigBaker.Bake(BuildRadarYaml(4));
                    int offset = FindSectionOffset(pack, MaxTracksSectionId);
                    Assert.True(offset >= HeaderSize);
                    return TruncatePack(pack, offset + 6);
                }

            case "truncated-payload":
                {
                    // Section header still declares the 4-byte payload, but only 2 payload bytes are present.
                    byte[] pack = ConfigBaker.Bake(BuildRadarYaml(4));
                    int offset = FindSectionOffset(pack, MaxTracksSectionId);
                    Assert.True(offset >= HeaderSize);
                    return TruncatePack(pack, offset + SectionHeaderSize + 2);
                }

            case "short-declared-payload":
                {
                    // Declared length 2 with 2 bytes present: valid section framing, wrong section 18 size.
                    byte[] pack = ConfigBaker.Bake(BuildRadarYaml(4));
                    int offset = FindSectionOffset(pack, MaxTracksSectionId);
                    Assert.True(offset >= HeaderSize);
                    byte[] mutated = (byte[])pack.Clone();
                    BinaryPrimitives.WriteUInt32LittleEndian(mutated.AsSpan(offset + 8), 2u);
                    return TruncatePack(mutated, offset + SectionHeaderSize + 2);
                }

            case "empty-payload":
                return AppendSection(baseline, MaxTracksSectionId, 0, 1, ReadOnlySpan<byte>.Empty);

            case "short-payload":
                return AppendSection(baseline, MaxTracksSectionId, 0, 1, new byte[] { 4, 0 });

            case "oversized-payload":
                return AppendSection(baseline, MaxTracksSectionId, 0, 1, new byte[8]);

            case "duplicate-section-18":
                {
                    byte[] once = AppendSection(baseline, MaxTracksSectionId, 0, 1, Int32Payload(4));
                    return AppendSection(once, MaxTracksSectionId, 0, 1, Int32Payload(8));
                }

            case "wrong-flags":
                return AppendSection(baseline, MaxTracksSectionId, 1, 1, Int32Payload(4));

            case "wrong-version":
                return AppendSection(baseline, MaxTracksSectionId, 0, 2, Int32Payload(4));

            case "encoded-0":
                return RewriteMaxTracks(ConfigBaker.Bake(BuildRadarYaml(4)), 0);

            case "encoded-257":
                return RewriteMaxTracks(ConfigBaker.Bake(BuildRadarYaml(4)), 257);

            case "encoded-negative":
                return RewriteMaxTracks(ConfigBaker.Bake(BuildRadarYaml(4)), -1);

            case "encoded-int-min":
                return RewriteMaxTracks(ConfigBaker.Bake(BuildRadarYaml(4)), int.MinValue);

            default:
                throw new ArgumentOutOfRangeException(nameof(mutation));
        }
    }

    private static byte[] RewriteMaxTracks(byte[] pack, int value)
    {
        int offset = FindSectionOffset(pack, MaxTracksSectionId);
        Assert.True(offset >= HeaderSize);
        byte[] mutated = (byte[])pack.Clone();
        BinaryPrimitives.WriteInt32LittleEndian(mutated.AsSpan(offset + SectionHeaderSize), value);
        return mutated;
    }

    private static byte[] TruncatePack(byte[] pack, int newLength)
    {
        byte[] result = new byte[newLength];
        Array.Copy(pack, result, newLength);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(16), (uint)(newLength - HeaderSize));
        return result;
    }

    private static int ReadSectionCount(byte[] pack) => BinaryPrimitives.ReadUInt16LittleEndian(pack.AsSpan(14));

    private static int FindSectionOffset(byte[] pack, int targetId)
    {
        int count = ReadSectionCount(pack);
        int offset = HeaderSize;
        for (int i = 0; i < count; i++)
        {
            int id = BinaryPrimitives.ReadUInt16LittleEndian(pack.AsSpan(offset));
            uint length = BinaryPrimitives.ReadUInt32LittleEndian(pack.AsSpan(offset + 8));
            if (id == targetId)
            {
                return offset;
            }

            offset += SectionHeaderSize + (int)length;
        }

        return -1;
    }

    private static byte[] AppendSection(byte[] pack, ushort id, ushort flags, ushort version, ReadOnlySpan<byte> payload)
    {
        int oldCount = ReadSectionCount(pack);
        byte[] result = new byte[pack.Length + SectionHeaderSize + payload.Length];
        pack.CopyTo(result, 0);
        Span<byte> header = result.AsSpan(pack.Length, SectionHeaderSize);
        BinaryPrimitives.WriteUInt16LittleEndian(header, id);
        BinaryPrimitives.WriteUInt16LittleEndian(header[2..], flags);
        BinaryPrimitives.WriteUInt16LittleEndian(header[4..], version);
        BinaryPrimitives.WriteUInt16LittleEndian(header[6..], 0);
        BinaryPrimitives.WriteUInt32LittleEndian(header[8..], (uint)payload.Length);
        payload.CopyTo(result.AsSpan(pack.Length + SectionHeaderSize));
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(14), (ushort)(oldCount + 1));
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(16), (uint)(result.Length - HeaderSize));
        return result;
    }

    private static byte[] Int32Payload(int value)
    {
        byte[] payload = new byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(payload, value);
        return payload;
    }

    private static string RadarKey(int capacity) =>
        "sensors/radar_" + capacity.ToString(CultureInfo.InvariantCulture) + ".simdef";

    private static string PlatformKey(int capacity) =>
        "platform_" + capacity.ToString(CultureInfo.InvariantCulture) + ".simdef";

    private static string ReadAirFixture() =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "air.yaml"));

    private static string ReadSyntheticAirframeFixture() =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "synthetic-airframe.yaml"));

    private static string BuildPlatformYaml(string basePlane, int radarCapacity)
    {
        string radarPath = RadarKey(radarCapacity);
        return basePlane +
            "\nrcs:\n  nose_m2: 20.0\n  beam_m2: 40.0\n  tail_m2: 20.0\n" +
            "sensor_mounts:\n  - kind: radar\n    asset: " + radarPath + "\n    offset_body_m: [4.0, 0.0, 0.0]\n";
    }

    private static string BuildTargetYaml(string basePlane) =>
        basePlane + "\nrcs:\n  nose_m2: 20.0\n  beam_m2: 40.0\n  tail_m2: 20.0\n";

    private static string BuildRadarYaml(int? maxTracks = null, string trackerExtra = "", int initM = 2, int initN = 3)
    {
        string maxTracksLine = maxTracks is { } value
            ? "  max_tracks: " + value.ToString(CultureInfo.InvariantCulture) + "\n"
            : string.Empty;
        return BuildRadarYamlCore(maxTracksLine + trackerExtra, initM, initN);
    }

    private static string BuildRadarYamlRaw(string rawMaxTracks) =>
        BuildRadarYamlCore("  max_tracks: " + rawMaxTracks + "\n", 2, 3);

    private static string BuildRadarYamlCore(string trackerExtra, int initM, int initN) =>
        InsertTrackerExtra(
            RadarYamlTemplate
            .Replace("__INIT_M__", initM.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("__INIT_N__", initN.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal),
            trackerExtra);

    private static string InsertTrackerExtra(string radarYaml, string trackerExtra)
    {
        if (trackerExtra.Length == 0)
        {
            return radarYaml;
        }

        return radarYaml.Replace("tracker:\n", "tracker:\n" + trackerExtra, StringComparison.Ordinal);
    }

    private static FlightState PlatformInit() =>
        new(new Vec3d(0.0, 0.0, 5000.0), new Vec3d(200.0, 0.0, 0.0), new Quatd(0.0, 0.0, 0.0, 1.0), default);

    private static FlightState TargetInit(int index, int count)
    {
        // Targets are spread across a narrow azimuth sector in the radar's main beam, with staggered
        // ranges and a closing velocity high enough to stay well outside the MLC notch. Velocities are
        // modest so tracks remain well separated and keep firm over the short warmup windows.
        double fraction = count <= 1 ? 0.0 : ((2.0 * index) / (count - 1)) - 1.0;
        double azimuthRad = 0.28 * fraction;
        double rangeM = 3000.0 + (400.0 * (index % 5));
        return new FlightState(
            new Vec3d(rangeM * Math.Cos(azimuthRad), rangeM * Math.Sin(azimuthRad), 5000.0),
            new Vec3d(-150.0, 0.0, 0.0),
            new Quatd(0.0, 0.0, 1.0, 0.0),
            default);
    }

    private static EntityHandle SpawnRadar(SimWorld world, SimDefSet assets, int capacity, byte faction = 1)
    {
        EntityHandle radar = world.SpawnAirframe(assets, PlatformKey(capacity), "air.simdef", null, PlatformInit(), faction);
        world.SetRadarCommand(radar, new RadarCommand { PowerOn = true, Mode = RfRadarMode.Stt });
        return radar;
    }

    private static EntityHandle[] SpawnTargets(SimWorld world, SimDefSet assets, int count)
    {
        EntityHandle[] handles = new EntityHandle[count];
        for (int i = 0; i < count; i++)
        {
            handles[i] = world.SpawnAirframe(assets, "target.simdef", "air.simdef", null, TargetInit(i, count), faction: 2);
        }

        return handles;
    }

    private static (int Active, int Firm) ReadTrackStats(SimWorld world, EntityHandle radar, TrackSlot[] buffer)
    {
        int capacity = world.GetRadarTrackCapacity(radar);
        int active = world.GetActiveRadarTracks(radar, buffer.AsSpan(0, capacity));
        int firm = 0;
        for (int i = 0; i < active; i++)
        {
            Assert.NotEqual(TrackLifecycleState.Dropped, buffer[i].State);
            if (buffer[i].State == TrackLifecycleState.Firm)
            {
                firm++;
            }
        }

        return (active, firm);
    }

    private static int CountOccupied(SimWorld world)
    {
        int occupied = 0;
        for (int i = 0; i < world.Entities.Generations.Length; i++)
        {
            if (world.Entities.Occupied[i])
            {
                occupied++;
            }
        }

        return occupied;
    }

    private const string RwrYaml = """
        role: rwr
        receiver:
          role: one_way_intercept
          passband: x
          coherence: non_coherent
          angle_tracker: monopulse
          steering: esa
          polarization: horizontal
          center_frequency_hz: 10000000000.0
          bandwidth_hz: 1000000000.0
          noise_figure_lin: 3.0
          min_detectable_signal_w: 1e-11
          system_loss_lin: 1.2
          antenna:
            mainlobe_gain_lin: 4.0
            sidelobe_gain_lin: 1.0
            half_beamwidth_rad: 3.141592653589793
        """;

    private const string ChaffYaml = """
        role: ballistic
        kind: chaff
        mass_kg: 0.2
        caliber_m: 0.05
        dispersion_rad: 0.0
        cd_curve:
          - [0.0, 1.2]
          - [2.0, 1.2]
        decoy:
          bloom_time_s: 0.1
          bloom_area_multiplier: 15.0
          burn_time_s: 10.0
          peak_intensity: 1.0
        peak_rcs_m2: 30.0
        """;

    private const string OrdnanceYaml = """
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
              burn_time_s: 4.0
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

    private const string RadarYamlTemplate = """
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
          eccm_flags: []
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
          eccm_flags: []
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
          init_m: __INIT_M__
          init_n: __INIT_N__
          coast_threshold_s: 2.0
          drop_threshold_s: 5.0
          gate_gamma: 500.0
          default_angle_range_m: 30000.0
          accel_decay_tau_s: 1.5
          imm:
            cv_process_noise_m2ps3: 2.0
            ca_process_noise_m2ps5: 400.0
            transition_cv_to_cv: 0.96
            transition_ca_to_ca: 0.92
            initial_vel_sigma_mps: 30.0
            initial_accel_sigma_mps2: 15.0
        """;
}
