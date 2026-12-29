using Spectre.Console;

namespace Bobcat.Console.Specs;

/// <summary>
/// How <c>bobcat run --failed</c> and <c>--repeat</c> hand each failed <c>AnyHistory</c> rule back the seed it
/// broke on (bobcat#1036). One host runs every selected specification, so a single
/// <c>BOBCAT_HISTORY_SEED</c> cannot give each its own: the seeds go into a file beside
/// <c>last-run.json</c>, named by <see cref="AnyHistory.SeedsVariable"/>, and each rule looks its own up by
/// the specification's identity and its words. The variable is set on this process only, so the host and
/// every supervised worker inherit it and nothing after this command does.
/// </summary>
internal static class HistorySeedReplays
{
    public const string FileName = "history-seeds.json";

    public static string PathFor(SpecProject project)
        => Path.Combine(project.Directory, "obj", "bobcat", FileName);

    public static void Hand(SpecProject project, LastRun last)
    {
        if (last.HistorySeeds.Count == 0) return;

        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(AnyHistory.SeedVariable)))
        {
            // The defaults do not change: a seed somebody chose wins over the one a rule last broke on
            AnsiConsole.MarkupLine($"[dim]{AnyHistory.SeedVariable} is set, so every AnyHistory rule starts from it, "
                                   + "not from the seed it last broke on.[/]");
            return;
        }

        var path = PathFor(project);
        try
        {
            HistorySeeds.WriteReplay(path, last.HistorySeeds);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            AnsiConsole.MarkupLine($"[dim]Could not write {Markup.Escape(path)}, so AnyHistory rules start from their own seeds: {Markup.Escape(e.Message)}[/]");
            return;
        }

        Environment.SetEnvironmentVariable(AnyHistory.SeedsVariable, path);

        var count = last.HistorySeeds.Count;
        AnsiConsole.MarkupLine($"Replaying {count} AnyHistory {(count == 1 ? "rule" : "rules")} from the seed {(count == 1 ? "it" : "each")} broke on:");
        foreach (var seed in last.HistorySeeds)
        {
            AnsiConsole.MarkupLine($"  [dim]{Markup.Escape(seed.Id)}:[/] always {Markup.Escape(seed.Rule)} [dim]({AnyHistory.SeedVariable}={seed.Seed})[/]");
        }
    }
}
