using System.Reflection;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Shouldly;

namespace Bobcat.Generators.Tests;

/// <summary>
/// bobcat#928: every BOBCAT diagnostic's help link is its section of the public diagnostics page, which ends with the
/// callout naming the AI skill that covers it. A new descriptor needs a helpLinkUri and an anchor on that page, or
/// this fails. The same idea as JasperFx's DiagnosticHelpLinkTests (jasperfx#1341).
/// </summary>
public class DiagnosticHelpLinkTests
{
    private const string Page = "https://bobcat.jasperfx.net/diagnostics";

    public static TheoryData<string, string> Descriptors()
    {
        var data = new TheoryData<string, string>();

        foreach (var field in typeof(Diagnostics).GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
                     .Where(x => x.FieldType == typeof(DiagnosticDescriptor)))
        {
            var descriptor = (DiagnosticDescriptor)field.GetValue(null)!;
            data.Add(descriptor.Id, descriptor.HelpLinkUri);
        }

        return data;
    }

    [Fact]
    public void found_the_descriptors()
    {
        Descriptors().Count().ShouldBeGreaterThan(15);
    }

    [Theory]
    [MemberData(nameof(Descriptors))]
    public void the_help_link_is_the_diagnostic_section_on_the_diagnostics_page(string id, string helpLinkUri)
    {
        helpLinkUri.ShouldBe($"{Page}#{id.ToLowerInvariant()}");
    }

    [Theory]
    [MemberData(nameof(Descriptors))]
    public void the_diagnostics_page_has_the_anchor(string id, string helpLinkUri)
    {
        shouldHaveAnchor(id, helpLinkUri);
    }

    [Theory]
    [MemberData(nameof(Descriptors))]
    public void the_section_names_its_ai_skill_through_the_generated_callout(string id, string helpLinkUri)
    {
        // The callout renders nothing for an id no skill covers, so every section carries one: a skill that starts
        // covering the id shows up after `npm run ai-skills:covers` without touching the page.
        sectionOf(id).ShouldContain($"<AiSkillCallout covers=\"{id}\" />",
            customMessage: $"{id}'s section of docs/diagnostics.md ({helpLinkUri}) has no <AiSkillCallout covers=\"{id}\" />");
    }

    [Fact]
    public void the_msbuild_warning_links_to_its_section_too()
    {
        // BOBCAT033 is an MSBuild <Warning>, not an analyzer descriptor
        var targets = XDocument.Load(Path.Combine(findRepositoryRoot(), "src", "Bobcat.Generators", "buildTransitive",
            "Bobcat.Generators.targets"));

        var warning = targets.Descendants("Warning").Single(x => (string?)x.Attribute("Code") == "BOBCAT033");
        var helpLink = (string?)warning.Attribute("HelpLink");

        helpLink.ShouldBe($"{Page}#bobcat033");
        shouldHaveAnchor("BOBCAT033", helpLink!);
        sectionOf("BOBCAT033").ShouldContain("<AiSkillCallout covers=\"BOBCAT033\" />");
    }

    private static void shouldHaveAnchor(string id, string helpLinkUri)
    {
        var anchor = id.ToLowerInvariant();
        var markdown = diagnosticsPage();

        (markdown.Contains($"id=\"{anchor}\"") || markdown.Contains($"{{#{anchor}}}"))
            .ShouldBeTrue($"{id} links to {helpLinkUri}, but docs/diagnostics.md has no '{anchor}' anchor");
    }

    /// <summary>The text from <paramref name="id"/>'s heading up to the next heading of the same level.</summary>
    private static string sectionOf(string id)
    {
        var markdown = diagnosticsPage();
        var marker = $"{{#{id.ToLowerInvariant()}}}";
        var at = markdown.IndexOf(marker, StringComparison.Ordinal);
        at.ShouldBeGreaterThan(-1, $"docs/diagnostics.md has no '{marker}' heading");

        var next = markdown.IndexOf("\n## ", at, StringComparison.Ordinal);
        return next < 0 ? markdown[at..] : markdown[at..next];
    }

    private static string diagnosticsPage()
        => File.ReadAllText(Path.Combine(findRepositoryRoot(), "docs", "diagnostics.md"));

    private static string findRepositoryRoot()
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
