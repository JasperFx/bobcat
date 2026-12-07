using System.Reflection;
using System.Text.RegularExpressions;
using Shouldly;

namespace Bobcat.ErrorReference;

/// <summary>
/// bobcat#931: what the error-reference tests of each package check against: the pages under <c>docs/errors</c> and
/// the callouts they end with. Compiled into Bobcat.Tests, Bobcat.Supervisor.Tests and Bobcat.EventModel.Tests by
/// link, because Bobcat.EventModel.Tests references no other Bobcat assembly. It takes no Bobcat type for the same
/// reason.
/// </summary>
internal static class ErrorReferencePages
{
    public const string Root = "https://bobcat.jasperfx.net/errors/";

    /// <summary>
    /// Every public exception type <paramref name="assembly"/> declares. A new one fails the package's test until it
    /// links to a page.
    /// </summary>
    public static Type[] PublicExceptionTypes(Assembly assembly)
        => assembly.GetExportedTypes()
            .Where(x => typeof(Exception).IsAssignableFrom(x))
            .OrderBy(x => x.FullName, StringComparer.Ordinal)
            .ToArray();

    /// <summary>
    /// <paramref name="ex"/> links to <paramref name="page"/>, its page exists and ends with the callout for its type,
    /// and its message ends with the <c>See</c> line exactly once when <paramref name="inMessage"/> says it should, or
    /// carries no link at all when it should not.
    /// </summary>
    public static void ShouldLinkTo(Exception ex, string page, bool inMessage)
    {
        var url = Root + page;
        var line = "See " + url;

        ex.HelpLink.ShouldBe(url);

        if (inMessage)
        {
            ex.Message.ShouldEndWith(Environment.NewLine + line);
            ex.Message.Split(line).Length.ShouldBe(2, "the See line appears exactly once");
            ex.ToString().ShouldContain(line);
        }
        else
        {
            ex.Message.ShouldNotContain(Root);
        }

        var file = PagePath(page);
        File.Exists(file).ShouldBeTrue($"{ex.GetType().Name} links to {url}, but {file} does not exist");

        var markdown = File.ReadAllText(file);
        markdown.ShouldStartWith("# " + ex.GetType().Name, customMessage: file);
        markdown.ShouldContain($"`{ex.GetType().FullName}`", customMessage: file);
        CalloutKeysIn(markdown).ShouldContain(ex.GetType().FullName!, file);
    }

    public static string ErrorsDirectory => Path.Combine(RepositoryRoot, "docs", "errors");

    public static string PagePath(string page) => Path.Combine(ErrorsDirectory, page + ".md");

    public static string CoversJsonPath
        => Path.Combine(RepositoryRoot, "docs", ".vitepress", "data", "ai-skills-covers.json");

    /// <summary>The keys of every <c>&lt;AiSkillCallout covers="..." /&gt;</c> in <paramref name="markdown"/>.</summary>
    public static IEnumerable<string> CalloutKeysIn(string markdown)
        => Regex.Matches(markdown, "<AiSkillCallout covers=\"([^\"]+)\"")
            .SelectMany(m => m.Groups[1].Value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));

    public static string RepositoryRoot
    {
        get
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory != null && !File.Exists(Path.Combine(directory.FullName, "bobcat.slnx")))
            {
                directory = directory.Parent;
            }

            return directory?.FullName ?? throw new InvalidOperationException(
                $"Could not find bobcat.slnx above {AppContext.BaseDirectory}");
        }
    }
}
