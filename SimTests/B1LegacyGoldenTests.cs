using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using SimCli;
using SimCore;
using SimCore.Contracts;
using Xunit;

namespace SimTests;

// Pre-B1 legacy identity goldens for MilSim Track B1 (supersonic aero/propulsion semantics).
// Every value here was captured from the clean baseline build at commit 40dc756 with the
// configs/ tree baked in memory (its packs match artifacts/b1-baseline-pack-hashes.txt).
// Do not edit a digest or header value to make a failing change pass: legacy packs,
// legacy schema 2-7/18 snapshots and legacy flight behaviour must stay byte- and
// bit-identical after B1. A deliberate rebaseline needs its reason recorded and an
// independent review.
public sealed class B1LegacyGoldenTests
{
    private const double Dt = 1.0 / 120;
    private const ulong LegacyConfigSetHash = 0x2f4fb5ed70f418f2UL;

#if SIM_INVARIANTS
    private const uint ExpectedBuildId = 2;
#else
    private const uint ExpectedBuildId = 1;
#endif

    private const string EngineLag = "\nthrust_lag_ms: 800\n";

    private const string Fuel = "\nfuel:\n  capacity_kg: 200\n  maximum_flow_kg_per_s: 24\n" +
        "  full_inertia: { x_kg_m2: 2000, y_kg_m2: 2500, z_kg_m2: 4000 }\n  full_cg_shift_x_m: 0.5\n";

    private const string FlyByWire = "\ncontrol:\n  mode: fbw\n" +
        "  actuators: { pitch_slew_rad_per_s: 1, roll_slew_rad_per_s: 2, yaw_slew_rad_per_s: 0.5 }\n" +
        "  damping: { pitch_s: 0.5, roll_s: 0.4, yaw_s: 0.6 }\n" +
        "  gain_schedule:\n    - { dynamic_pressure_pa: 1000, gain_multiplier_lin: 1 }\n" +
        "    - { dynamic_pressure_pa: 5000, gain_multiplier_lin: 0.5 }\n" +
        "  load_factor: { maximum_lin: 4, minimum_lin: -1, knee_lin: 0.5, proportional_lin: 0.1, integral_per_s: 0.8 }\n" +
        "  angle_of_attack: { maximum_deg: 8, minimum_deg: -6, knee_lin: 0.2, gain_per_rad: 8 }\n";

    private const string Gear = """

        landing_gear:
          nose: { x_m: 2, y_m: 0, z_m: 1 }
          right_main: { x_m: -1, y_m: 1, z_m: 1 }
          spring_n_per_m: 40000
          damping_ns_per_m: 3000
          mu_lin: 0.6
          slip_mps: 1
          area_m2: 10
          delta_cd0_lin: 0.02

        """;

    private sealed record FrozenPack(int Length, string Sha256);

    // Sorted inventory of configs/ at baseline plus the explicit R-74M2 ballpark addition
    // (17 .simdef packs; packs.txt is checked separately below). Keys use the normalised
    // forward-slash pack path. The 16 pre-R-74M2 packs retain their frozen bytes.
    private static readonly Dictionary<string, FrozenPack> FrozenPacks = new(StringComparer.Ordinal)
    {
        ["f16-test-airframe.simdef"] = new(25914, "EB814D46BB54B1F24D277AD42640EC7F285D1C44C253BDC45E4BD3B059B425AD"),
        ["flat-grass.simdef"] = new(97, "936130E8846AD69EABB8096A9A1BDB643CEA499D50B4935B4E8D79FDA93383DD"),
        ["ordnance/r74m2.simdef"] = new(894, "7FADCF68EF6DEE0E0946A43E7E4752CF5F0FF98EC030B8919FEECDEFBCC76DA5"),
        ["radars/an-apg-66.simdef"] = new(1188, "79FA11F0FAF0771E1D3FAAB9AC1638C6A01D5FFD9499BD769FFB1F960DDE1B5F"),
        ["reference/cold-war/mprf-fighter-radar.simdef"] = new(402, "3106BC72172776012ACF0309B8A747A3C546D0FF3DCE3396AF9B33C1BEB355C6"),
        ["reference/cold-war/mprf-fighter.simdef"] = new(549, "4AFA510DE8F9107D3879B54046F4E77E73202B67474EA1FD6AAF69480BEC1320"),
        ["reference/cold-war/sarh-missile.simdef"] = new(587, "00A6AE739AD0487F6E18770F75970B3DE1A63C3820F2F2F4F3A92592678F844E"),
        ["reference/modern/aesa-fighter.simdef"] = new(724, "8877FFD691DC4576DB4CCE1389876B1F7F0F49D65CB71F1812D33849B5B01D0A"),
        ["reference/modern/aesa-radar.simdef"] = new(402, "C839495E399BE4E9BBEB424365B58CD5D9F437AB17DDD2B587A6C1A25EB7CF51"),
        ["reference/modern/arh-missile.simdef"] = new(547, "70008727589D54B1A282EB92B6473D2B6B79FF29F48861B17A74ACEE3C5373DA"),
        ["reference/modern/arh-seeker.simdef"] = new(402, "7C12F1FAFE1B181C07A60ED113893E03825FD404B72257543977FAF683AC201C"),
        ["reference/modern/drfm-pod.simdef"] = new(259, "CDE3B8BA9D0C39C042B4A6F14CE67D2D4D3454E393E90CB680E23D359264A035"),
        ["reference/modern/rwr-esm.simdef"] = new(109, "7617790227E05EE7012BC874A55039CDBF6619727F4BD4A49F0886DEF6D8A40F"),
        ["reference/wwii/freya-1940.simdef"] = new(431, "F52C63F6E7C126DB9CF88169F387189E4EE4656194D1B271FC2FA59A7CB27CF0"),
        ["reference/wwii/wuerzburg-riese-1943.simdef"] = new(447, "08C0DD6CAA1412A7082B207212920F7E1123FDDCFB8293726072F4C7D1EF404C"),
        ["standard-atmosphere.simdef"] = new(120, "9A805B4B2AC760697A8F6F1D212C1020402DC23B4F91B05A42FAC1D130837824"),
        ["synthetic-airframe.simdef"] = new(392, "74EAF207A7CF2D7720B4BBC7A0B4783C5D21322A789973066BFAA77E41298E56"),
    };

    private const int PacksTxtBytes = 549;
    private const string PacksTxtSha256 = "E74875B95EB63C4EB5E2EBF009D0F5A49C2556834B5EFAE374D4F7EA7DB65218";

    [Fact]
    public void BakedConfigsMatchThePreB1PackBytesAndConfigSetIdentity()
    {
        SortedDictionary<string, ReadOnlyMemory<byte>> packs = ConfigBaker.BakeDirectory(RepoConfigRoot());
        Assert.Equal(FrozenPacks.Count, packs.Count);
        foreach (var (key, expected) in FrozenPacks)
        {
            Assert.True(packs.TryGetValue(key, out ReadOnlyMemory<byte> actual), $"Missing frozen config pack '{key}'.");
            Assert.True(expected.Length == actual.Length, $"{key}: baked pack length {actual.Length} != frozen {expected.Length}.");
            Assert.True(expected.Sha256 == Sha256(actual.Span), $"{key}: baked pack SHA-256 {Sha256(actual.Span)} != frozen {expected.Sha256}.");
        }

        string packsTxt = string.Join('\n', packs.Keys) + "\n";
        byte[] packsTxtBytes = Encoding.UTF8.GetBytes(packsTxt);
        Assert.Equal(PacksTxtBytes, packsTxtBytes.Length);
        Assert.Equal(PacksTxtSha256, Sha256(packsTxtBytes));

        SimDefSet set = SimDef.Load(packs);
        set.VerifySensorMounts();
        Assert.Equal(LegacyConfigSetHash, set.ConfigSetHash);
        Assert.Single(set.Atmospheres);
        Assert.Single(set.Terrains);
        Assert.Equal(4, set.Airframes.Count);
    }

    [Fact]
    public void LegacyScaffoldReplayKeepsTheFrozenDefaultDigest()
    {
        SimWorld world = new(Dt, 1, 16, 16, 17);
        var input = new PlayerInput { ThrottleLin = 0.3 };
        SimWorld.AdvanceSteps(ref world, in input, 120, Dt);
        Assert.Equal(120UL, world.Tick);
        Assert.Equal(0.811197999750177, world.Position.X);
        Assert.Equal(0.0, world.Position.Y);
        Assert.Equal(0.0, world.Position.Z);
        Assert.Equal("61FDF05D1D20D9A578A8F9C799C339380A41F6002088B557BF443561EAC5EFED", Hex(Digest(in world)));
    }

    // Legacy `SimCli run-airframe <configs bake> <airframe> standard-atmosphere flat-grass 240`
    // driven through the same public API. Positions and state digests were captured at baseline;
    // the state digest covers ConfigSetHash, so these differ from runs over the stale
    // artifacts/f16-test-packs bake (which is not the configs/ identity). The config-set
    // hash changed again when the R-74M2 ballpark asset was intentionally added; positions
    // remain identical and only the ConfigSetHash-dependent state digests below were refreshed.
    [Theory]
    [InlineData("synthetic-airframe.simdef", 0.05130475211264039, 118.34348740620686, 997.0967892160331, "099C65EF11B9C49D1589E944A2462A8E830CFFF6F8ACC0815D4E9F58F41114C9")]
    [InlineData("f16-test-airframe.simdef", 0.36797543311317304, 127.20782244921979, 986.7613339337511, "DCC84141EAB0F41D3678F323CA3BEBBBAC631F1BF1353797FDA4446AA2241524")]
    public void BakedReferenceAirframesMatchTheFrozenRunAirframeTrajectory(string airframeKey, double x, double y, double z, string digest)
    {
        SimDefSet set = SimDef.Load(ConfigBaker.BakeDirectory(RepoConfigRoot()));
        Assert.Equal(LegacyConfigSetHash, set.ConfigSetHash);
        double heightM = set.Terrains["flat-grass.simdef"].SampleSurface(0, 0).HeightM + 1000;
        var initial = new FlightState(new Vec3d(0, 0, heightM), new Vec3d(0, 60, 0),
            FrameRotation.BodyToWorld(0, 0, 0), default);
        SimWorld world = SimWorld.CreateFlight(Dt, 1, 16, 16, set, airframeKey, "standard-atmosphere.simdef", initial, "flat-grass.simdef");
        var input = new PlayerInput { ThrottleLin = 0.4 };
        SimWorld.AdvanceSteps(ref world, in input, 240, Dt);

        Assert.Equal(240UL, world.Tick);
        Vec3d position = world.AirframeState.PositionM;
        Assert.Equal(x, position.X);
        Assert.Equal(y, position.Y);
        Assert.Equal(z, position.Z);
        Assert.Equal(digest, Hex(Digest(in world)));
    }

    // Each trajectory is flown in four throttle/pitch/roll/yaw phases; a snapshot is taken after
    // the second phase (tick 75) and the world, a restored copy and a scratch clone must all
    // reach the same frozen final digest at tick 120.
    private static readonly Phase[] LegacyManeuver =
    [
        new(new PlayerInput { ThrottleLin = 0.2 }, 30),
        new(new PlayerInput { ThrottleLin = 1.0, PitchLin = 0.35 }, 45),
        new(new PlayerInput { ThrottleLin = 0.6, RollLin = 0.25, YawLin = -0.4 }, 30),
        new(new PlayerInput { ThrottleLin = 0.0 }, 15)
    ];

    [Theory]
    [InlineData("fuel", "FlightFixtures/synthetic-airframe.yaml", Fuel, 5u, "b1e655a18f3c51ba", "695a0a638a0a9fbd",
        "E1D91A90B4922E93D208ECDB0A9C71AC55D472DBB8DF9BBD4D1CA37B82B1AB60",
        "5AB4EE9C67FD03C4522E1B3A25E89C59668D31869B0A2146D498C51CE20CD714")]
    [InlineData("engine lag", "FlightFixtures/synthetic-airframe.yaml", EngineLag, 4u, "95a015a91d02bdaf", "695a0a638a0a9fbd",
        "9E08CFB60EA831501851A860035DF8CCD4FA1551CD75C01C0EDF0CE604922081",
        "561375A605E2340962E7384E5242B84302FD584B3198708C78B5B19A7D6CB30D")]
    [InlineData("lagged engine lag fuel fly-by-wire", "TailFixtures/lagged-airframe.yaml", EngineLag + Fuel + FlyByWire, 6u, "bcf9c0393819ee09", "695a0a638a0a9fbd",
        "E192779CAA066D1E25E9AB17E27033D993FD953D310372CC9D5791541F77918E",
        "A24F6AA447AF8B407EC982F5429BF1204176B45E23A6B3C0E198E6B98A447EBF")]
    public void LegacyEngineAndControlTrajectoriesKeepFrozenSnapshotAndFinalDigests(string scenario, string fixture, string extension, uint schema,
        string configSetHash, string rngStateHash, string snapshotDigest, string finalDigest)
    {
        var (set, world) = CreateLegacyWorld(Dt, fixture, extension);
        Fly(ref world, LegacyManeuver[0]);
        Fly(ref world, LegacyManeuver[1]);
        Assert.Equal(75UL, world.Tick);

        byte[] beforeCapture = Digest(in world);
        Assert.True(snapshotDigest == Hex(beforeCapture), $"{scenario}: pre-capture digest {Hex(beforeCapture)}");
        SimSnapshot snapshot = SimWorld.CaptureSnapshot(in world);
        Assert.True(snapshotDigest == Hex(Digest(in world)), $"{scenario}: capture mutated the live world.");
        SimSnapshotHeader header = snapshot.Header;
        Assert.Equal(schema, header.SchemaVersion);
        Assert.Equal(ExpectedBuildId, header.BuildId);
        Assert.Equal(75UL, header.Tick);
        Assert.Equal(set.ConfigSetHash, header.ConfigSetHash);
        Assert.True(ParseHexUInt64(configSetHash) == header.ConfigSetHash, $"{scenario}: header config hash 0x{header.ConfigSetHash:x16}");
        Assert.True(ParseHexUInt64(rngStateHash) == header.RngStateHash, $"{scenario}: header RNG hash 0x{header.RngStateHash:x16}");

        var (_, restored) = CreateLegacyWorld(Dt, fixture, extension);
        Assert.True(SimWorld.TryRestoreSnapshot(in snapshot, ref restored));
        Assert.True(snapshotDigest == Hex(Digest(in restored)), $"{scenario}: restored digest {Hex(Digest(in restored))}");
        var (_, scratch) = CreateLegacyWorld(Dt, fixture, extension);
        SimWorld.CloneForScratch(in world, ref scratch);
        Assert.True(snapshotDigest == Hex(Digest(in scratch)), $"{scenario}: clone digest {Hex(Digest(in scratch))}");

        for (int phase = 2; phase < LegacyManeuver.Length; phase++)
        {
            Fly(ref world, LegacyManeuver[phase]);
            Fly(ref restored, LegacyManeuver[phase]);
            Fly(ref scratch, LegacyManeuver[phase]);
        }

        Assert.Equal(120UL, world.Tick);
        Assert.Equal(120UL, restored.Tick);
        Assert.Equal(120UL, scratch.Tick);
        Assert.True(finalDigest == Hex(Digest(in world)), $"{scenario}: live final digest {Hex(Digest(in world))}");
        Assert.True(finalDigest == Hex(Digest(in restored)), $"{scenario}: restored final digest {Hex(Digest(in restored))}");
        Assert.True(finalDigest == Hex(Digest(in scratch)), $"{scenario}: scratch final digest {Hex(Digest(in scratch))}");
    }

    // Three phases of throttle/pitch/roll/yaw, a snapshot at tick 90, then a fourth phase to tick 120.
    private static readonly Phase[] SnapshotManeuver =
    [
        new(new PlayerInput { ThrottleLin = 0.2 }, 30),
        new(new PlayerInput { ThrottleLin = 1.0, PitchLin = 0.5 }, 30),
        new(new PlayerInput { ThrottleLin = 0.7, RollLin = 0.3, YawLin = -0.5 }, 30),
        new(new PlayerInput { ThrottleLin = 0.0 }, 30)
    ];

    // One legacy world per single-body snapshot schema the baseline can produce for a flown
    // flight: 2 plain flight, 3 tail-flow lag, 4 engine spool lag, 5 fuel, 6 FBW control,
    // 7 landing gear. B1 must not renumber these or change their header/state digests.
    [Theory]
    [InlineData("flight basic", "FlightFixtures/synthetic-airframe.yaml", "", false, 2u, "4c80c28b66c7d218", "695a0a638a0a9fbd",
        "A68D215A597C50942621410B59F3F74E7D88C0CD8E5BEC91BAF6B2F1817F37EF",
        "521818A67B79725787B640BB0B6C9655051BE26F66C3D3C6718ABDC6C311CE3B")]
    [InlineData("tail flow lag", "TailFixtures/lagged-airframe.yaml", "", false, 3u, "1f091aa4666499b8", "695a0a638a0a9fbd",
        "95C60250B95C758DEE1AE3055CB2B9727D0ED75DC97D777C766E9B9B686CB796",
        "512F3737CF1DF15F47C8D91F0E11DBA997EEC3C0CFE00F667ABC7A32F7896141")]
    [InlineData("engine spool", "FlightFixtures/synthetic-airframe.yaml", EngineLag, false, 4u, "95a015a91d02bdaf", "695a0a638a0a9fbd",
        "478BF3E9DAD0F22608D8451D32A70FE9563D568EBBC8B4054A90B0CA7A31BB3A",
        "42D0272BE019F992883494612DF81447D1CB9355B34FF40204EEA15EC1AABB0C")]
    [InlineData("fuel", "FlightFixtures/synthetic-airframe.yaml", Fuel, false, 5u, "b1e655a18f3c51ba", "695a0a638a0a9fbd",
        "1973D47BF82B5165DE07043D472838BA53E256A8BD9B5F90C9C493312041DEB2",
        "935E1ACEA5C26F405EAAEFF2834E2E77313FD2DA955A8DFCA8C4DA349EED580E")]
    [InlineData("fuel with FBW control", "FlightFixtures/synthetic-airframe.yaml", Fuel + FlyByWire, false, 6u, "aa88fd6d5896ee1d", "695a0a638a0a9fbd",
        "4AFCE733CBEBEB033383D82DA3659F36251959E852FB0535199EB01723B77FF2",
        "F745F6CE9A2396A32520B53C156E470C5DBF0659AD2EE0AEB6F4335C7C1BF78B")]
    [InlineData("landing gear", "FlightFixtures/synthetic-airframe.yaml", Gear, true, 7u, "ed2e30a39b74fb8d", "695a0a638a0a9fbd",
        "D7FB683782EB62DC509666D7434A9FB91E611F8DDD8103B8BC5B75E9D12352DC",
        "42EBA5C58DE26A6966A2FC12533297E24351BE9AAF6E90C17130F8BD2EDB364E")]
    public void LegacySingleBodySnapshotsKeepFrozenSchemaHeadersDigestsAndRestoreParity(string scenario, string fixture, string extension, bool withTerrain,
        uint schema, string configSetHash, string rngStateHash, string snapshotDigest, string finalDigest)
    {
        var (set, world) = CreateLegacyWorld(Dt, fixture, extension, withTerrain);
        Fly(ref world, SnapshotManeuver[0]);
        Fly(ref world, SnapshotManeuver[1]);
        Fly(ref world, SnapshotManeuver[2]);
        Assert.Equal(90UL, world.Tick);

        byte[] beforeCapture = Digest(in world);
        Assert.True(snapshotDigest == Hex(beforeCapture), $"{scenario}: pre-capture digest {Hex(beforeCapture)}");
        SimSnapshot snapshot = SimWorld.CaptureSnapshot(in world);
        Assert.True(snapshotDigest == Hex(Digest(in world)), $"{scenario}: capture mutated the live world.");
        SimSnapshotHeader header = snapshot.Header;
        Assert.True(schema == header.SchemaVersion, $"{scenario}: schema {header.SchemaVersion}");
        Assert.Equal(ExpectedBuildId, header.BuildId);
        Assert.Equal(90UL, header.Tick);
        Assert.Equal(set.ConfigSetHash, header.ConfigSetHash);
        Assert.True(ParseHexUInt64(configSetHash) == header.ConfigSetHash, $"{scenario}: header config hash 0x{header.ConfigSetHash:x16}");
        Assert.True(ParseHexUInt64(rngStateHash) == header.RngStateHash, $"{scenario}: header RNG hash 0x{header.RngStateHash:x16}");

        var (_, restored) = CreateLegacyWorld(Dt, fixture, extension, withTerrain);
        Assert.True(SimWorld.TryRestoreSnapshot(in snapshot, ref restored));
        Assert.True(snapshotDigest == Hex(Digest(in restored)), $"{scenario}: restored digest {Hex(Digest(in restored))}");
        var (_, scratch) = CreateLegacyWorld(Dt, fixture, extension, withTerrain);
        SimWorld.CloneForScratch(in world, ref scratch);
        Assert.True(snapshotDigest == Hex(Digest(in scratch)), $"{scenario}: clone digest {Hex(Digest(in scratch))}");

        Fly(ref world, SnapshotManeuver[3]);
        Fly(ref restored, SnapshotManeuver[3]);
        Fly(ref scratch, SnapshotManeuver[3]);
        Assert.Equal(120UL, world.Tick);
        Assert.Equal(120UL, restored.Tick);
        Assert.Equal(120UL, scratch.Tick);
        Assert.True(finalDigest == Hex(Digest(in world)), $"{scenario}: live final digest {Hex(Digest(in world))}");
        Assert.True(finalDigest == Hex(Digest(in restored)), $"{scenario}: restored final digest {Hex(Digest(in restored))}");
        Assert.True(finalDigest == Hex(Digest(in scratch)), $"{scenario}: scratch final digest {Hex(Digest(in scratch))}");
    }

    // Two legacy synthetic airframes (the second banked) and one F-16 with terrain, flown through
    // multi-body SoA snapshots. Multi-body legacy stays schema 18 with the frozen header/state
    // digests; only a dual-regime entity may select schema 20.
    [Fact]
    public void LegacyMultiBodySnapshotKeepsFrozenSchemaEighteenHeaderDigestAndRestoreParity()
    {
        SimDefSet assets = SimDef.Load(ConfigBaker.BakeDirectory(RepoConfigRoot()));
        Assert.Equal(LegacyConfigSetHash, assets.ConfigSetHash);
        SimWorld world = SimWorld.CreateMultiBody(Dt, 3003UL, 16, 4096, assets.ConfigSetHash);
        EntityHandle h1 = world.SpawnAirframe(assets, "synthetic-airframe.simdef", "standard-atmosphere.simdef", null,
            new FlightState(new Vec3d(0, 0, 5000), new Vec3d(200, 0, 0), new Quatd(0, 0, 0, 1), default), faction: 1);
        EntityHandle h2 = world.SpawnAirframe(assets, "f16-test-airframe.simdef", "standard-atmosphere.simdef", "flat-grass.simdef",
            new FlightState(new Vec3d(2500, 0, 5200), new Vec3d(-150, 0, 0), new Quatd(0, 0, 1, 0), default), faction: 2);
        EntityHandle h3 = world.SpawnAirframe(assets, "synthetic-airframe.simdef", "standard-atmosphere.simdef", null,
            new FlightState(new Vec3d(500, 80, 5100), new Vec3d(180, 10, 0), FrameRotation.BodyToWorld(0, 0.03, 0), default), faction: 1);

        var first = new PlayerInput { ThrottleLin = 0.6, PitchLin = 0.1 };
        SimWorld.AdvanceSteps(ref world, in first, 60, Dt);
        SimWorld.AdvanceSteps(ref world, default, 60, Dt);
        Assert.Equal(120UL, world.Tick);

        byte[] beforeCapture = Digest(in world);
        Assert.Equal("B56E6291FCAF8528F9EA6B5C24642420510C6FAEEB4FAB5BF4018D86C2093A90", Hex(beforeCapture));
        SimSnapshot snapshot = SimWorld.CaptureSnapshot(in world);
        Assert.Equal("B56E6291FCAF8528F9EA6B5C24642420510C6FAEEB4FAB5BF4018D86C2093A90", Hex(Digest(in world)));
        SimSnapshotHeader header = snapshot.Header;
        Assert.Equal(18u, header.SchemaVersion);
        Assert.Equal(ExpectedBuildId, header.BuildId);
        Assert.Equal(120UL, header.Tick);
        Assert.Equal(LegacyConfigSetHash, header.ConfigSetHash);
        Assert.Equal(0xa815da8cd1cf11deUL, header.RngStateHash);

        Assert.True(world.TryGetAirframeState(h1, out FlightState state1, out SubsystemKills kills1) && kills1 == SubsystemKills.None);
        Assert.True(world.TryGetAirframeState(h2, out FlightState state2, out SubsystemKills kills2) && kills2 == SubsystemKills.None);
        Assert.True(world.TryGetAirframeState(h3, out FlightState state3, out SubsystemKills kills3) && kills3 == SubsystemKills.None);
        Assert.Equal(new Vec3d(192.04740024983272, 0, 4972.97411196478), state1.PositionM);
        Assert.Equal(new Vec3d(2350.3764550520823, -1.3152774360597903E-18, 5194.233457426664), state2.PositionM);
        Assert.Equal(new Vec3d(674.2485458826811, 94.53524880719226, 5105.133101458736), state3.PositionM);

        SimWorld scratch = SimWorld.CreateMultiBody(Dt, 0UL, 16, 4096, assets.ConfigSetHash);
        Assert.True(SimWorld.TryRestoreSnapshot(in snapshot, ref scratch));
        Assert.Equal("B56E6291FCAF8528F9EA6B5C24642420510C6FAEEB4FAB5BF4018D86C2093A90", Hex(Digest(in scratch)));
        SimWorld clone = SimWorld.CreateMultiBody(Dt, 0UL, 16, 4096, assets.ConfigSetHash);
        SimWorld.CloneForScratch(in world, ref clone);
        Assert.Equal("B56E6291FCAF8528F9EA6B5C24642420510C6FAEEB4FAB5BF4018D86C2093A90", Hex(Digest(in clone)));

        var second = new PlayerInput { ThrottleLin = 0.4, RollLin = 0.2 };
        SimWorld.AdvanceSteps(ref world, in second, 60, Dt);
        SimWorld.AdvanceSteps(ref scratch, in second, 60, Dt);
        SimWorld.AdvanceSteps(ref clone, in second, 60, Dt);
        Assert.Equal(180UL, world.Tick);
        Assert.Equal(180UL, scratch.Tick);
        Assert.Equal(180UL, clone.Tick);
        const string FinalDigest = "C3B970181F36FA26A2D70EB9024EFD1E893172FBC64652C4731947122C58F1AE";
        Assert.Equal(FinalDigest, Hex(Digest(in world)));
        Assert.Equal(FinalDigest, Hex(Digest(in scratch)));
        Assert.Equal(FinalDigest, Hex(Digest(in clone)));
    }

    private sealed record Phase(PlayerInput Input, int Steps);

    private static void Fly(ref SimWorld world, Phase phase) => SimWorld.AdvanceSteps(ref world, phase.Input, phase.Steps, Dt);

    private static (SimDefSet Set, SimWorld World) CreateLegacyWorld(double dt, string fixture, string extension, bool withTerrain = false)
    {
        var packs = new Dictionary<string, ReadOnlyMemory<byte>>
        {
            ["airframe.simdef"] = ConfigBaker.Bake(Fixture(fixture) + extension),
            ["air.simdef"] = ConfigBaker.Bake(Fixture("FlightFixtures/air.yaml"))
        };
        if (withTerrain)
        {
            packs["ground.simdef"] = ConfigBaker.Bake(Fixture("FlightFixtures/flat-grass.yaml"));
        }

        SimDefSet set = SimDef.Load(packs);
        var initial = new FlightState(new Vec3d(0, 0, 1000), new Vec3d(0, 60, -6), FrameRotation.BodyToWorld(0, 0, 0), default);
        SimWorld world = SimWorld.CreateFlight(dt, 1, 16, 16, set, "airframe.simdef", "air.simdef", initial, withTerrain ? "ground.simdef" : null);
        return (set, world);
    }

    private static byte[] Digest(in SimWorld world)
    {
        var digest = new byte[32];
        SimWorld.ComputeStateHash(in world, digest);
        return digest;
    }

    private static string Hex(ReadOnlySpan<byte> bytes) => Convert.ToHexString(bytes);

    private static string Sha256(ReadOnlySpan<byte> bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    private static ulong ParseHexUInt64(string hex) => ulong.Parse(hex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);

    private static string Fixture(string relative) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, relative));

    private static string RepoConfigRoot()
    {
        foreach (string start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
        {
            for (DirectoryInfo? directory = new(start); directory is not null; directory = directory.Parent)
            {
                string candidate = Path.Combine(directory.FullName, "configs");
                if (File.Exists(Path.Combine(candidate, "reference", "README.md")))
                {
                    return candidate;
                }
            }
        }

        throw new DirectoryNotFoundException("Could not locate the repository configs/ directory from the test host.");
    }
}
