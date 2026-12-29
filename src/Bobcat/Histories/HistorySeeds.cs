using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Bobcat;

/// <summary>
/// The seed an <see cref="AnyHistory"/> rule broke on (bobcat#1036): the rule in the reader's words, and the
/// seed whose history broke it. A specification with several rules may carry one per rule that broke.
/// </summary>
public sealed record HistorySeed(string Rule, int Seed);

/// <summary>
/// One failing seed to replay, as <c>bobcat run --failed</c> and <c>--repeat</c> hand it to a run: the
/// specification's identity, the rule and the seed (bobcat#1036).
/// </summary>
public sealed record HistorySeedReplay(string Id, string Rule, int Seed);

/// <summary>
/// Reading and replaying the seeds <see cref="AnyHistory"/> rules failed on (bobcat#1036). A failure names its
/// seed in its message (<c>replay it with BOBCAT_HISTORY_SEED=7</c>), the recording carries it
/// (<see cref="ScenarioRecorder.Recording.HistorySeeds"/>), and a replay file named by
/// <see cref="AnyHistory.SeedsVariable"/> hands each specification back the seed it failed on.
/// </summary>
public static partial class HistorySeeds
{
    [GeneratedRegex(@"BOBCAT_HISTORY_SEED=(-?\d+)", RegexOptions.CultureInvariant)]
    private static partial Regex seedInMessage();

    /// <summary>
    /// The seed a failure message names, or null when it names none. Out of process the message is all a
    /// supervisor or a ledger has, so this is how they find the seed.
    /// </summary>
    public static int? In(string? failureMessage)
    {
        if (string.IsNullOrEmpty(failureMessage)) return null;
        var match = seedInMessage().Match(failureMessage);
        return match.Success && int.TryParse(match.Groups[1].Value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var seed)
            ? seed
            : null;
    }

    private static readonly JsonSerializerOptions json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    /// <summary>Write a replay file for <see cref="AnyHistory.SeedsVariable"/> to name.</summary>
    public static void WriteReplay(string path, IEnumerable<HistorySeedReplay> seeds)
    {
        if (Path.GetDirectoryName(path) is { Length: > 0 } directory) Directory.CreateDirectory(directory);
        File.WriteAllText(path, JsonSerializer.Serialize(seeds.ToList(), json));
    }

    /// <summary>The seeds in a replay file. Empty when there is none or it cannot be read: a replay never fails a run.</summary>
    public static IReadOnlyList<HistorySeedReplay> ReadReplay(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return [];

        try
        {
            return JsonSerializer.Deserialize<List<HistorySeedReplay>>(File.ReadAllText(path), json) ?? [];
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static (string Path, DateTime Written, IReadOnlyList<HistorySeedReplay> Seeds)? _cached;

    /// <summary>
    /// The seed the replay file gives <paramref name="identity"/>'s <paramref name="rule"/>, or null. Matched
    /// exactly, as identities are everywhere else: a rule whose words changed is checked from its own seed.
    /// </summary>
    internal static int? ReplayFor(string? identity, string rule)
    {
        if (identity is null) return null;
        var path = Environment.GetEnvironmentVariable(AnyHistory.SeedsVariable);
        if (string.IsNullOrWhiteSpace(path)) return null;

        IReadOnlyList<HistorySeedReplay> seeds;
        try
        {
            var written = File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue;
            var cached = _cached;
            if (cached is { } c && c.Path == path && c.Written == written)
            {
                seeds = c.Seeds;
            }
            else
            {
                seeds = ReadReplay(path);
                _cached = (path, written, seeds);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        return seeds.FirstOrDefault(x => string.Equals(x.Id, identity, StringComparison.Ordinal)
                                         && string.Equals(x.Rule, rule, StringComparison.Ordinal))?.Seed;
    }
}
