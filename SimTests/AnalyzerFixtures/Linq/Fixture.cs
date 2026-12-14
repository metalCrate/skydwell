using System.Linq;

namespace AnalyzerFixtures;

public static class Fixture
{
    public static object Run(int[] values) => values.Where(value => value == 1);
}
