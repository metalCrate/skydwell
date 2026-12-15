using System.Linq;

namespace AnalyzerFixtures;

public static class Fixture
{
    public static int Run(int[] values) =>
        values
            .Where(value => value > 0)
            .Select(value => value * 2)
            .OrderBy(value => value)
            .ToList()
            .ToArray()
            .Count(value => value > 0)
        + (values.Any(v => v == 1) ? values.First(v => v == 1) : 0);
}
