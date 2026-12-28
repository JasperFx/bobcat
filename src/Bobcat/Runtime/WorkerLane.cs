using System.Globalization;

namespace Bobcat.Runtime;

/// <summary>
/// Which lane of a supervised run this process is (bobcat#984, new in 1.6.0). The supervisor sets
/// <see cref="Variable"/> on every worker it launches, <c>bobcat run --workers N</c> and
/// <c>bobcat soak --workers N</c> included, so a suite started from the command line can give each lane its
/// own database, schema or port, as a host's <c>EnvironmentFor</c> already could.
/// </summary>
/// <remarks>
/// Lanes are numbered from 0 and bounded by the number of workers asked for, not by the processes started: a
/// discovery, isolated or recycled worker is lane 0, because it never runs while the lanes do. So a suite
/// provisions as many databases as workers. A process nobody supervised has no lane.
/// </remarks>
public static class WorkerLane
{
    /// <summary>The environment variable: the lane number, from 0.</summary>
    public const string Variable = "BOBCAT_LANE";

    /// <summary>This process's lane, or null when no supervisor launched it.</summary>
    public static int? Current
        => int.TryParse(Environment.GetEnvironmentVariable(Variable), NumberStyles.None, CultureInfo.InvariantCulture,
            out var lane)
            ? lane
            : null;
}
