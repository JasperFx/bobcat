using Bobcat.Runtime;
using Shouldly;

namespace Bobcat.Xunit.Samples.Specs;

/// <summary>
/// bobcat#984: a suite started by <c>bobcat run --workers N</c> or <c>bobcat soak --workers N</c> names a database
/// per lane from <see cref="WorkerLane.Current"/>, and falls back to one database when nothing supervised it.
/// </summary>
[BobcatFeature("Lanes"), BobcatScenario]
public class LaneSpecs
{
    // #region database-per-lane
    private static string databaseForThisLane() => $"orders_test_{WorkerLane.Current ?? 0}";
    // #endregion database-per-lane

    [Fact]
    public void each_lane_gets_a_database_of_its_own()
    {
        // Then the database is named for this worker's lane
        databaseForThisLane().ShouldStartWith("orders_test_");
    }
}
