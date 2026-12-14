using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using SimCli;
using SimCore;
using SimCore.Contracts;
using Xunit;

namespace SimTests;

public sealed class AssetPipelineTests
{
    private const string AtmosphereYaml = """
        role: atmosphere
        origin_altitude_nm: 0.001
        seed: 42
        wind:
          - altitude_m: 0
            velocity: { x_mps: 2, y_mps: 0, z_mps: 0 }
          - altitude_m: 2000
            velocity: { x_mps: 10, y_mps: 0, z_mps: 0 }
        gust:
          min: { x_m: 0, y_m: 0, z_m: 0 }
          max: { x_m: 100, y_m: 100, z_m: 100 }
          start_ms: 0
          end_ms: 10000
          amplitude: { x_mps: 1, y_mps: 2, z_mps: 3 }
        """;

    private const string TerrainYaml = """
        role: terrain
        min_x_m: -100
        min_y_m: -100
        max_x_m: 100
        max_y_m: 100
        origin_height_m: 3
        slope_x_deg: 45
        slope_y_rad: 0
        roughness_m: 0.1
        material: Grassland
        """;

    [Fact]
    public void BakeAndLoadBothProductionRoles()
    {
        byte[] atmosphere = ConfigBaker.Bake(AtmosphereYaml);
        byte[] terrain = ConfigBaker.Bake(TerrainYaml);
        Assert.Equal(atmosphere, ConfigBaker.Bake(AtmosphereYaml));
        Assert.Equal(1.852, BinaryPrimitives.ReadDoubleLittleEndian(atmosphere.AsSpan(32)), 12);
        var set = SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>>
        {
            ["terrain.simdef"] = terrain,
            ["atmosphere.simdef"] = atmosphere
        });

        Assert.Equal(5, set.Terrains["terrain.simdef"].SampleSurface(2, 0).HeightM, 12);
        var air = set.Atmospheres["atmosphere.simdef"];
        Assert.InRange(air.Sample(default, 0).WindMps.X, 2.007, 2.008);
        Assert.NotEqual(0, air.Sample(new Vec3d(50, 50, 50), 5).WindMps.Y);
    }

    [Theory]
    [InlineData("role: terrain\nrole: atmosphere")]
    [InlineData("role: &r atmosphere\norigin_altitude_m: 0")]
    [InlineData("role: !!str atmosphere\norigin_altitude_m: 0")]
    [InlineData("role: atmosphere\norigin_altitude_m: .nan")]
    [InlineData("role: atmosphere\norigin_altitude_m: 0\norigin_altitude_nm: 0")]
    [InlineData("role: atmosphere\norigin_altitude_m: 0\nextra: 1")]
    [InlineData("role: airframe")]
    public void InvalidYamlIsRejected(string yaml)
    {
        Exception? error = Record.Exception(() => ConfigBaker.Bake(yaml));
        Assert.True(error is InvalidDataException or YamlDotNet.Core.YamlException);
    }

    [Fact]
    public void HashMatchesApprovedGoldenVectors()
    {
        byte[] a = Convert.FromHexString("534B594445460D0A01000000FFFF0100100000000100010001000000040000002A000000");
        byte[] b = Convert.FromHexString("534B594445460D0A01000000FFFF01001000000001000100010000000400000007000000");
        var one = new Dictionary<string, ReadOnlyMemory<byte>> { ["a.simdef"] = a };
        var two = new Dictionary<string, ReadOnlyMemory<byte>> { ["b.simdef"] = b, ["a.simdef"] = a };
        AssertDigest(one, "95EE2FEE8696D1EDAD1BB8F586C3FA9E6C96943A11649BCD262ACFF145DDCFF4", 0x7249CCD054EC7F4A);
        AssertDigest(two, "77A7A229061BA781CD5910CD950FC77938E2B9EB806BCE02BE0A210CC656060F", 0x3C162A03D529A8F5);
        Assert.Throws<InvalidDataException>(() => SimDef.Load(one));
    }

    [Fact]
    public void PackReaderRejectsCorruptionAndSkipsUnknownOptionalSections()
    {
        byte[] pack = ConfigBaker.Bake(TerrainYaml);
        byte[] future = AddSection(pack, required: false);
        Assert.Single(Load(future).Terrains);
        Assert.NotEqual(Load(pack).ConfigSetHash, Load(future).ConfigSetHash);
        Assert.Throws<InvalidDataException>(() => Load(AddSection(pack, required: true)));
        Assert.Throws<InvalidDataException>(() => Load(pack[..^1]));
        Assert.Throws<InvalidDataException>(() => Load([.. pack, 0]));
        byte[] major = (byte[])pack.Clone();
        major[8] = 2;
        Assert.Throws<InvalidDataException>(() => Load(major));
        byte[] length = (byte[])pack.Clone();
        BinaryPrimitives.WriteUInt32LittleEndian(length.AsSpan(28), uint.MaxValue);
        Assert.Throws<InvalidDataException>(() => Load(length));
        byte[] invalidMaterial = (byte[])pack.Clone();
        invalidMaterial[^1] = 255;
        Assert.Throws<InvalidDataException>(() => Load(invalidMaterial));
        Assert.Throws<InvalidDataException>(() => SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>>
        {
            ["sub/a.simdef"] = pack,
            ["sub\\a.simdef"] = pack
        }));
    }

    [Fact]
    public void PublishRoundTripsAndPreservesAnExistingDestination()
    {
        using var root = new TemporaryDirectory();
        string source = Directory.CreateDirectory(Path.Combine(root.Path, "authoring")).FullName;
        string destination = Path.Combine(root.Path, "packs");
        File.WriteAllText(Path.Combine(source, "terrain.yml"), TerrainYaml);
        ulong expected = ConfigBaker.VerifyDirectory(source).ConfigSetHash;
        Assert.Equal(expected, ConfigBaker.PublishDirectory(source, destination + Path.DirectorySeparatorChar).ConfigSetHash);
        Assert.Equal(expected, SimDef.LoadDirectory(destination,
            File.ReadAllLines(Path.Combine(destination, "packs.txt"))).ConfigSetHash);
        Assert.Throws<IOException>(() => ConfigBaker.PublishDirectory(source, destination));
        Assert.Throws<InvalidDataException>(() => ConfigBaker.PublishDirectory(source, Path.Combine(source, "nested")));
        Assert.Equal(expected, SimDef.LoadDirectory(destination, ["terrain.simdef"]).ConfigSetHash);
        Assert.Throws<InvalidDataException>(() => SimDef.LoadDirectory(destination, ["../terrain.simdef"]));
    }

    [Fact]
    public void FileBackedWindowsLookupAcceptsCaseVariantsAndRejectsDuplicateIdentity()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var root = new TemporaryDirectory();
        string folder = Directory.CreateDirectory(Path.Combine(root.Path, "Nested")).FullName;
        File.WriteAllBytes(Path.Combine(folder, "Terrain.simdef"), ConfigBaker.Bake(TerrainYaml));
        SimDefSet set = SimDef.LoadDirectory(root.Path, ["nested/terrain.SIMDEF"]);
        Assert.True(set.Terrains.ContainsKey("nested/terrain.SIMDEF"));
        Assert.Throws<InvalidDataException>(() =>
            SimDef.LoadDirectory(root.Path, ["Nested/Terrain.simdef", "nested/terrain.SIMDEF"]));
    }

    private static SimDefSet Load(byte[] pack) =>
        SimDef.Load(new Dictionary<string, ReadOnlyMemory<byte>> { ["terrain.simdef"] = pack });

    private static byte[] AddSection(byte[] pack, bool required)
    {
        byte[] result = [.. pack, 2, 0, (byte)(required ? 1 : 0), 0, 1, 0, 0, 0, 1, 0, 0, 0, 42];
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(10), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(14), 2);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(16), (uint)(result.Length - 20));
        return result;
    }

    private static void AssertDigest(Dictionary<string, ReadOnlyMemory<byte>> packs, string digest, ulong fold)
    {
        byte[] bytes = SimDef.ComputeConfigSetDigest(packs);
        Assert.Equal(digest, Convert.ToHexString(bytes));
        Assert.Equal(fold, BinaryPrimitives.ReadUInt64BigEndian(bytes) ^
            BinaryPrimitives.ReadUInt64BigEndian(bytes.AsSpan(8)) ^
            BinaryPrimitives.ReadUInt64BigEndian(bytes.AsSpan(16)) ^
            BinaryPrimitives.ReadUInt64BigEndian(bytes.AsSpan(24)));
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("skydwell-fixtures-").FullName;

        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
