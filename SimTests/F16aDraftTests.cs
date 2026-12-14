using System;
using System.IO;
using SimCli;
using Xunit;

namespace SimTests;

public sealed class F16aDraftTests
{
    // The reference draft must stay unusable until its missing data is sourced. See calibration/f16a/SOLVER_GAPS.md.
    [Fact]
    public void TheIncompleteReferenceDraftIsRejected()
    {
        string source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "DraftFixtures", "f16a_nasa_reference.yaml"));
        InvalidDataException error = Assert.Throws<InvalidDataException>(() => ConfigBaker.Bake(source));
        Assert.Contains("maximum_thrust_n", error.Message, StringComparison.Ordinal);
    }
}
