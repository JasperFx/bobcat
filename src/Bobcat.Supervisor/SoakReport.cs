using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Bobcat.Supervisor;

/// <summary>Renders a <see cref="SoakResults"/>: for a person, for a machine, and for a comment beside a trait.</summary>
public static class SoakReport
{
    /// <summary>The version of the JSON's shape. An added field keeps it; a breaking change moves it.</summary>
    public const int SchemaVersion = 1;

    private const int repetitionsNamed = 10;

    public static string ToText(SoakResults results)
    {
        var text = new StringBuilder();
        text.AppendLine($"Soak: {results.Tests.Count} test(s), {results.Times} repetition(s) asked for, "
                        + $"{conditions(results.Workers, results.FreshProcesses)}, retries off, {duration(results.Elapsed)}");

        if (results.Neighbours is { } neighbours)
        {
            text.AppendLine($"Interleaved: {Math.Min(neighbours, results.NeighbourPool)} of {results.NeighbourPool} other test(s) in every "
                            + $"repetition, not counted; seed {results.Seed} (--seed {results.Seed} replays it)");
        }

        if (results.AbortReason is { } abort) text.AppendLine($"ABORTED: {abort}");
        if (results.Interrupted) text.AppendLine("INTERRUPTED: these are the repetitions that finished first");
        if (results.OutOfTime) text.AppendLine("The time budget ran out, so tests ran fewer times than asked for");

        // The least reliable first; the rest keep discovery order
        var tests = results.Tests.OrderByDescending(t => t.FailureRate ?? 0).ToList();
        foreach (var test in tests)
        {
            text.AppendLine();
            text.AppendLine($"  {test.DisplayName}");
            text.AppendLine($"    {rate(test)}{(test.StoppedEarly ? ", stopped early" : "")}"
                            + (test.Isolated ? $" [isolated: {conditions(1, true)}]" : ""));

            if (test.Skipped > 0) text.AppendLine($"    skipped {test.Skipped} time(s), which is not evidence either way");
            if (test.NoVerdict > 0)
            {
                text.AppendLine($"    no verdict {test.NoVerdict} time(s): {firstLine(test.NoVerdictReason)}");
            }

            foreach (var failure in test.Failures)
            {
                text.AppendLine($"    x{failure.Count} {headline(failure)}");
                text.AppendLine($"      repetition {string.Join(", ", failure.Repetitions.Take(repetitionsNamed))}"
                                + (failure.Count > repetitionsNamed ? $" and {failure.Count - repetitionsNamed} more" : ""));

                foreach (var neighbour in failure.FailedNeighbours.Take(3))
                {
                    text.AppendLine($"      {neighbour.Count} of {failure.Count} just after a neighbour failed: {neighbour.DisplayName}");
                }
            }

            if (test.Captures.Count > 0 || test.CapturesSkipped > 0)
            {
                text.AppendLine($"    captured after {test.Captures.Select(c => c.Repetition).Distinct().Count()} failed attempt(s)"
                                + (test.CapturesSkipped > 0 ? $", {test.CapturesSkipped} more not captured (the cap)" : "")
                                + (test.Captures.Count > 0 ? $": {Path.GetDirectoryName(test.Captures[0].Directory)}" : ""));
                foreach (var capture in test.Captures.Where(c => c.Error is not null).Take(3))
                {
                    text.AppendLine($"      repetition {capture.Repetition} ({capture.Source}): {capture.Error}");
                }
            }

            if (test.Durations is { } d)
            {
                text.AppendLine($"    median {duration(d.Median)}, p95 {duration(d.P95)}, "
                                + $"slowest {duration(d.Slowest)} (repetition {d.SlowestRepetition})");
            }
        }

        if (results.Workers > 1 && results.Tests.Any(t => t.Failed > 0 && !t.Isolated))
        {
            text.AppendLine();
            text.AppendLine("These ran in parallel, against copies of themselves. If the workers share a database, a queue or a "
                            + "port, a failure here can be the copies colliding, which an ordinary run never does. "
                            + "Soak serially before calling the test flaky.");
        }

        var evidence = tests.Where(t => t.Runs > 0).ToList();
        if (evidence.Count > 0)
        {
            text.AppendLine();
            text.AppendLine("One line each, to paste beside a Retry trait or to justify removing one:");
            foreach (var test in evidence)
            {
                text.AppendLine($"  {test.DisplayName}");
                text.AppendLine($"    // {EvidenceLine(results, test)}");
            }
        }

        return text.ToString().TrimEnd();
    }

    /// <summary>
    /// One line saying what was measured, when, on which commit and how, to stand beside the trait
    /// it justifies.
    /// </summary>
    public static string EvidenceLine(SoakResults results, SoakTest test)
    {
        var line = $"Soaked {results.StartedAt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}{(results.Commit is { } commit ? $" at {commit}" : "")}: {rate(test)}, "
                   + (test.Isolated ? conditions(1, true) : conditions(results.Workers, results.FreshProcesses))
                   + (test.Isolated || results.Neighbours is not { } neighbours
                       ? ""
                       : $", interleaved with {Math.Min(neighbours, results.NeighbourPool)} other tests (seed {results.Seed})");

        return test.Failures.Count == 0
            ? line
            : line + "; " + string.Join(", ", test.Failures
                .GroupBy(f => f.ErrorType ?? firstLine(f.Example))
                .Select(g => $"{g.Key} x{g.Sum(f => f.Count)}"));
    }

    /// <summary>The machine view. A figure nobody measured is null, never 0.</summary>
    public static string ToJson(SoakResults results)
    {
        var tests = new JsonArray();
        foreach (var test in results.Tests)
        {
            var failures = new JsonArray();
            foreach (var failure in test.Failures)
            {
                failures.Add((JsonNode)new JsonObject
                {
                    ["count"] = failure.Count,
                    ["errorType"] = failure.ErrorType,
                    ["messageShape"] = failure.MessageShape,
                    ["example"] = failure.Example,
                    ["stackTrace"] = failure.StackTrace,
                    ["repetitions"] = new JsonArray([.. failure.Repetitions.Select(x => (JsonNode)x)]),
                    ["failedNeighbours"] = new JsonArray([
                        .. failure.FailedNeighbours.Select(n => (JsonNode)new JsonObject { ["displayName"] = n.DisplayName, ["count"] = n.Count })
                    ])
                });
            }

            tests.Add((JsonNode)new JsonObject
            {
                ["uid"] = test.Uid,
                ["displayName"] = test.DisplayName,
                ["runs"] = test.Runs,
                ["passed"] = test.Passed,
                ["failed"] = test.Failed,
                ["skipped"] = test.Skipped,
                ["noVerdict"] = test.NoVerdict,
                ["noVerdictReason"] = test.NoVerdictReason,
                ["failureRate"] = test.FailureRate,
                ["failureRateLow"] = test.Range?.Low,
                ["failureRateHigh"] = test.Range?.High,
                ["isolated"] = test.Isolated,
                ["stoppedEarly"] = test.StoppedEarly,
                ["durations"] = test.Durations is not { } d ? null : new JsonObject
                {
                    ["fastestMs"] = d.Fastest.TotalMilliseconds,
                    ["medianMs"] = d.Median.TotalMilliseconds,
                    ["p95Ms"] = d.P95.TotalMilliseconds,
                    ["slowestMs"] = d.Slowest.TotalMilliseconds,
                    ["slowestRepetition"] = d.SlowestRepetition
                },
                ["failures"] = failures,
                ["captures"] = new JsonArray([
                    .. test.Captures.Select(c => (JsonNode)new JsonObject
                    {
                        ["repetition"] = c.Repetition,
                        ["source"] = c.Source,
                        ["directory"] = c.Directory,
                        ["error"] = c.Error,
                        ["files"] = new JsonArray([
                            .. c.Files.Select(f => (JsonNode)new JsonObject { ["name"] = f.Name, ["bytes"] = f.Bytes, ["omitted"] = f.Omitted })
                        ])
                    })
                ]),
                ["capturesSkipped"] = test.CapturesSkipped,
                ["evidence"] = test.Runs == 0 ? null : EvidenceLine(results, test)
            });
        }

        return new JsonObject
        {
            ["schemaVersion"] = SchemaVersion,
            ["startedAt"] = results.StartedAt,
            ["elapsedMs"] = results.Elapsed.TotalMilliseconds,
            ["commit"] = results.Commit,
            ["times"] = results.Times,
            ["workers"] = results.Workers,
            ["freshProcesses"] = results.FreshProcesses,
            ["outOfTime"] = results.OutOfTime,
            ["interrupted"] = results.Interrupted,
            ["abortReason"] = results.AbortReason,
            ["neighbours"] = results.Neighbours,
            ["neighbourPool"] = results.Neighbours is null ? null : results.NeighbourPool,
            ["seed"] = results.Seed,
            ["exitCode"] = results.ExitCode,
            ["tests"] = tests
        }.ToJsonString(new JsonSerializerOptions
        {
            WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        });
    }

    private static string rate(SoakTest test) => test.Range is not { } range
        ? "never ran"
        : $"{test.Failed} of {test.Runs} runs failed ({percent(test.FailureRate!.Value)}, 95% range {percent(range.Low)} to {percent(range.High)})";

    private static string conditions(int workers, bool fresh) => (workers, fresh) switch
    {
        (1, false) => "serial in one process",
        (1, true) => "serial, a fresh process each time",
        (_, false) => $"parallel on {workers} workers",
        (_, true) => $"parallel on {workers} workers, a fresh process each time"
    };

    // Invariant, so a line pasted into source reads the same whoever's machine wrote it.
    private static string percent(double fraction) => (fraction * 100).ToString("0.#", CultureInfo.InvariantCulture) + "%";

    private static string duration(TimeSpan time) => time switch
    {
        { TotalSeconds: < 1 } => FormattableString.Invariant($"{time.TotalMilliseconds:0}ms"),
        { TotalMinutes: < 1 } => FormattableString.Invariant($"{time.TotalSeconds:0.0}s"),
        _ => FormattableString.Invariant($"{time.TotalMinutes:0.0}m")
    };

    // xUnit's message already starts with the exception type; other frameworks' does not.
    private static string headline(SoakFailure failure)
    {
        var message = firstLine(failure.Example);
        return failure.ErrorType is not { } type || message.StartsWith(type, StringComparison.Ordinal)
            ? message
            : $"{type}: {message}";
    }

    private static string firstLine(string? message)
        => message?.Split('\n').Select(x => x.Trim()).FirstOrDefault(x => x.Length > 0) ?? "(no message)";
}
