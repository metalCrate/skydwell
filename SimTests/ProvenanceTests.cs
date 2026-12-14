using System;
using System.IO;
using SimCli;
using Xunit;

namespace SimTests;

public sealed class ProvenanceTests
{
    private const string Block = "meta:\n  schema_version: 1\n  status: draft\n  sources: []\n  estimates:\n" +
        "    - \"Every value is synthetic test data and describes no real aircraft.\"\n";

    private static readonly string Source = File.ReadAllText(
        Path.Combine(AppContext.BaseDirectory, "FlightFixtures", "synthetic-airframe.yaml")).ReplaceLineEndings("\n");

    [Fact]
    public void ProvenanceEditsLeaveThePackBytesUnchanged()
    {
        Assert.Contains(Block, Source, StringComparison.Ordinal);
        string cited = Source.Replace(Block, "meta:\n  schema_version: 1\n  status: locked\n" +
            "  sources: [\"Report A, table 1\", \"Report B\"]\n  estimates: []\n", StringComparison.Ordinal);
        Assert.Equal(ConfigBaker.Bake(Source), ConfigBaker.Bake(cited));
    }

    [Theory]
    [InlineData("")]
    [InlineData("meta: draft\n")]
    [InlineData("meta: { status: draft, sources: [], estimates: [] }\n")]
    [InlineData("meta: { schema_version: 2, status: draft, sources: [], estimates: [] }\n")]
    [InlineData("meta: { schema_version: 1, status: final, sources: [], estimates: [] }\n")]
    [InlineData("meta: { schema_version: 1, status: draft, estimates: [] }\n")]
    [InlineData("meta: { schema_version: 1, status: draft, sources: [] }\n")]
    [InlineData("meta: { schema_version: 1, status: draft, sources: none, estimates: [] }\n")]
    [InlineData("meta: { schema_version: 1, status: draft, sources: [\" \"], estimates: [] }\n")]
    [InlineData("meta: { schema_version: 1, status: draft, sources: [], estimates: [{ a: b }] }\n")]
    [InlineData("meta: { schema_version: 1, status: draft, sources: [], estimates: [], author: x }\n")]
    [InlineData("meta: { schema_version: 1, status: calibrated, sources: [], estimates: [] }\n")]
    [InlineData("meta: { schema_version: 1, status: locked, sources: [], estimates: [] }\n")]
    public void MissingOrInvalidProvenanceIsRejected(string block) =>
        Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(Source.Replace(Block, block, StringComparison.Ordinal)));
}
