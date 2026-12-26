using System.Text.Json;

namespace Bobcat.Supervisor;

/// <summary>
/// One suite's test counts set against a record kept in a file (bobcat#992): the gate's count check
/// (<see cref="GateDeclaration.CountChanges"/>) for a supervised run outside a gate, which is what a CI
/// job is. <c>bobcat run --counts</c> is this from the command line.
/// </summary>
/// <remarks>
/// <para>
/// The gate's record belongs to one machine and moves by itself. A CI machine has no last run, so here
/// the record is a file somebody chose to write, meant to be committed: tests that stop running show
/// up in the change that stopped them. That is why nothing is recorded unless <see cref="Record"/> is
/// called, and why a missing record is a problem rather than a first run.
/// </para>
/// The file is a <see cref="GateCounts"/>: a JSON map from suite to <see cref="UnitCounts"/>, so several
/// suites share one.
/// </remarks>
/// <param name="Unit">The suite's name in the file, <c>{project}.{framework}</c> by convention.</param>
/// <param name="Recorded">What the file says, or null when it had nothing for this suite.</param>
/// <param name="Current">This run's counts, or null when the run did not establish any.</param>
/// <param name="Failed">Fewer tests were discovered or more were skipped than the file says, or no test ran.</param>
/// <param name="Message">What to print, whichever way it went.</param>
public sealed record CountCheck(string Unit, UnitCounts? Recorded, UnitCounts? Current, bool Failed, string Message)
{
    /// <summary>
    /// The exit code of the run and this check together. The tests did run, so counts alone make a red
    /// build (1), never an unknown one (2), and never improve on what the run says.
    /// </summary>
    public int ExitCodeFor(SupervisorResults results) => Math.Max(results.ExitCode, Failed ? 1 : 0);

    /// <summary>
    /// Why <paramref name="path"/> cannot be used, or null when it can. Ask before the run: a mistyped
    /// path would otherwise be found out, or not, only after the whole suite has run.
    /// </summary>
    /// <param name="recording">True when the run will write the file, which then need not exist.</param>
    public static string? Problem(string path, string unit, bool recording)
    {
        if (!File.Exists(path))
        {
            return recording ? null : $"There is no count record at {path}. Record one from a run you trust, and commit it.";
        }

        GateCounts counts;
        try
        {
            counts = GateCounts.Read(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            // Recording over it too: the other suites' counts in it would be lost
            return $"The count record at {path} could not be read: {e.Message}";
        }

        return recording || counts.For(unit) is not null
            ? null
            : $"The count record at {path} has nothing for {unit}"
              + (counts.Units.Count == 0 ? "." : $"; it has {string.Join(", ", counts.Units.Order(StringComparer.Ordinal))}.");
    }

    /// <summary>
    /// Compare <paramref name="results"/> with the record at <paramref name="path"/>. Never writes it.
    /// The run must have been of the whole suite; a leg of a sharded one counts, because every leg
    /// discovers the whole suite.
    /// </summary>
    public static CountCheck Against(string path, string unit, SupervisorResults results)
    {
        if (Problem(path, unit, recording: false) is { } problem) return new CountCheck(unit, null, null, true, problem);

        var recorded = GateCounts.Read(path).For(unit)!;
        if (countsOf(results) is not { } current)
        {
            return new CountCheck(unit, recorded, null, false, $"Counts not checked: the run of {unit} did not finish.");
        }

        if (GateCountChange.Compare(unit, recorded, current, 0, 0, reason: null) is { } change)
        {
            return new CountCheck(unit, recorded, current, true,
                $"COUNTS FAILED: {unit} {change.Describe()}, against the record at {path}. "
                + "If that was intended, record the new counts and commit the file.");
        }

        // A leg sees only its own skips, so fewer than recorded says nothing there.
        var better = current.Discovered > recorded.Discovered
                     || (results.ShardLeg is null && current.Skipped < recorded.Skipped);

        return new CountCheck(unit, recorded, current, false, better
            ? $"Counts passed: {unit} {describe(current, results)}, better than the recorded {describe(recorded)}. "
              + "Record the new counts so that losing the difference is noticed."
            : $"Counts passed: {unit} {describe(current, results)}, as recorded.");
    }

    /// <summary>
    /// Write this run's counts for <paramref name="unit"/> to <paramref name="path"/>, keeping every other
    /// suite's. Refused, as a failed check, when the counts can't be trusted: the run did not finish, a
    /// result was never established, it was one leg of a sharded suite, or no test ran.
    /// </summary>
    public static CountCheck Record(string path, string unit, SupervisorResults results)
    {
        if (Problem(path, unit, recording: true) is { } problem) return new CountCheck(unit, null, null, true, problem);

        var counts = File.Exists(path) ? GateCounts.Read(path) : GateCounts.Empty();
        var recorded = counts.For(unit);

        CountCheck refuse(string why) => new(unit, recorded, null, true, $"Counts not recorded: {why}. {path} is unchanged.");

        if (results.ShardLeg is not null) return refuse("this was one leg of a sharded run, which sees only its own skipped tests");
        if (countsOf(results) is not { } current || results.Indeterminate.Count > 0)
        {
            return refuse($"the run of {unit} left results unknown, so its counts can't be trusted");
        }

        if (current.Discovered == 0) return refuse($"{unit} ran no tests");

        try
        {
            counts.Record(unit, current).Save(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return refuse(e.Message);
        }

        return new CountCheck(unit, recorded, current, false, recorded is null || recorded == current
            ? $"Counts recorded: {unit} {describe(current)}, in {path}."
            : $"Counts recorded: {unit} {describe(current)}, was {describe(recorded)}, in {path}.");
    }

    /// <summary>
    /// A leg's own share moves whenever the legs are balanced again, so what it is judged on is the whole
    /// suite's discovered count, which every leg sees. Its skips are its own: a leg that skipped more than
    /// the whole suite is recorded as skipping is still a rise.
    /// </summary>
    private static UnitCounts? countsOf(SupervisorResults results)
        => UnitCounts.Of(results) is not { } counts
            ? null
            : results.ShardLeg is { } leg
                ? counts with { Discovered = leg.TotalTests }
                : counts;

    private static string describe(UnitCounts counts, SupervisorResults? results = null)
        => results?.ShardLeg is null
            ? $"discovered {counts.Discovered}, skipped {counts.Skipped}"
            : $"discovered {counts.Discovered} (skipped {counts.Skipped} in this leg)";
}
