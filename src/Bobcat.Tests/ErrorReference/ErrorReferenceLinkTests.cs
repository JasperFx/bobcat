using System.Text.Json;
using Bobcat.Engine;
using Bobcat.ErrorReference;
using Bobcat.Runtime;
using Shouldly;

namespace Bobcat.Tests.ErrorReference;

/// <summary>
/// bobcat#931, the .NET 11 train rule from jasperfx#1341: every public exception Bobcat throws links to its page in the
/// Bobcat error reference through <see cref="Exception.HelpLink"/>, that page exists and ends with the generated
/// callout naming the AI skill that covers it, and the exceptions whose message is Bobcat's own words end it with the
/// <c>See</c> line too. The ones whose message is a specification's own failure text set <see cref="Exception.HelpLink"/>
/// only.
/// </summary>
public class ErrorReferenceLinkTests
{
    private static readonly EnvironmentLoss loss = new("Checkout/pays by card", typeof(SpecCatastrophicException).FullName!,
        "the database is gone");

    /// <summary>The page each exception links to, and whether its message carries the link as well.</summary>
    public static TheoryData<string, Exception, bool> Linked => new()
    {
        { "spec-critical-exception", new SpecCriticalException("stop"), false },
        { "spec-critical-exception", new SpecCriticalException("stop", new InvalidOperationException()), false },
        { "spec-catastrophic-exception", new SpecCatastrophicException("the app did not start"), false },
        { "spec-catastrophic-exception", new SpecCatastrophicException("the app did not start", new TimeoutException()), false },
        { "spec-environment-lost-exception", new SpecEnvironmentLostException(loss), true },
        { "bobcat-configuration-exception", new BobcatConfigurationException("the ledger file was empty"), true },
        { "bobcat-configuration-exception", new BobcatConfigurationException("bad", new IOException()), true },
        { "spec-assertion-exception", new SpecAssertionException("1 specification step failed"), false },
        { "spec-assertion-exception", new SpecAssertionException("wrong", new InvalidOperationException()), false },
        { "bad-cell-exception", new BadCellException("The cell 'x' could not be read as Int32"), false },
        { "bad-cell-exception", new BadCellException("unreadable", new FormatException()), false },
        { "pending-specification-exception", new PendingSpecificationException("Booking/cancels"), true },
        { "preflight-exception", failedPreflight(), true }
    };

    [Theory]
    [MemberData(nameof(Linked))]
    public void links_to_its_page(string page, Exception ex, bool inMessage)
    {
        ErrorReferencePages.ShouldLinkTo(ex, page, inMessage);
    }

    [Fact]
    public void every_public_exception_type_in_bobcat_links_to_a_page()
    {
        // A new public exception fails here until it has a page and a row in Linked
        var linked = Linked.Select(x => x.Data.Item2.GetType()).ToHashSet();

        ErrorReferencePages.PublicExceptionTypes(typeof(SpecCriticalException).Assembly)
            .Where(x => !linked.Contains(x))
            .ShouldBeEmpty();
    }

    [Fact]
    public void the_messages_keep_their_text_ahead_of_the_link()
    {
        new SpecEnvironmentLostException(loss).Message.ShouldBe(
            "Environment lost in Checkout/pays by card: the database is gone (this scenario did not run)"
            + Environment.NewLine + "See https://bobcat.jasperfx.net/errors/spec-environment-lost-exception");

        new PendingSpecificationException("Booking/cancels").Message.ShouldBe(
            "pending specification in strict mode: Booking/cancels"
            + Environment.NewLine + "See https://bobcat.jasperfx.net/errors/pending-specification-exception");
    }

    [Fact]
    public void a_catastrophic_message_stays_the_authors_own()
    {
        // Every halted scenario repeats it inside its SpecEnvironmentLostException, which carries the link once
        new SpecCatastrophicException("the app did not start").Message.ShouldBe("the app did not start");
    }

    [Fact]
    public void someone_who_clears_the_help_link_gets_the_bare_message()
    {
        var ex = new BobcatConfigurationException("the ledger file was empty") { HelpLink = null };

        ex.Message.ShouldBe("the ledger file was empty");
    }

    [Fact]
    public void the_preflight_message_lists_every_failed_check_then_the_link()
    {
        var ex = failedPreflight();

        // AggregateException's own message adds each inner exception's message in parentheses
        ex.Message.ShouldBe("Environment check failures:" + Environment.NewLine
                            + "Postgres is reachable: Connection refused (Connection refused)" + Environment.NewLine
                            + "See https://bobcat.jasperfx.net/errors/preflight-exception");
        ex.InnerExceptions.Count.ShouldBe(1);
    }

    [Fact]
    public void every_bobcat_exception_the_ai_skills_cover_has_a_page_with_the_callout()
    {
        var covers = JsonSerializer.Deserialize<Dictionary<string, string[]>>(File.ReadAllText(ErrorReferencePages.CoversJsonPath))!;

        var called = Directory.GetFiles(ErrorReferencePages.ErrorsDirectory, "*.md")
            .SelectMany(file => ErrorReferencePages.CalloutKeysIn(File.ReadAllText(file)))
            .ToHashSet();

        // Bobcat.CritterStack.* is WolverineFx.Bobcat's, in the Wolverine repository, and its page is in Wolverine's docs
        var ours = covers.Keys
            .Where(x => x.StartsWith("Bobcat.", StringComparison.Ordinal) && !x.StartsWith("Bobcat.CritterStack.", StringComparison.Ordinal))
            .ToArray();

        ours.ShouldNotBeEmpty();
        ours.Where(x => !called.Contains(x)).ShouldBeEmpty("covered by an AI skill, but no page in docs/errors names it");
    }

    [Fact]
    public void every_error_page_ends_with_the_callout_and_is_in_the_index()
    {
        var index = File.ReadAllText(Path.Combine(ErrorReferencePages.ErrorsDirectory, "index.md"));
        var pages = Directory.GetFiles(ErrorReferencePages.ErrorsDirectory, "*.md")
            .Where(x => Path.GetFileName(x) != "index.md")
            .ToArray();

        pages.Length.ShouldBeGreaterThan(10);

        foreach (var file in pages)
        {
            var markdown = File.ReadAllText(file);

            // The callout renders nothing for a type no skill covers yet, so every page carries one
            markdown.TrimEnd().ShouldEndWith("/>", customMessage: file);
            ErrorReferencePages.CalloutKeysIn(markdown).ShouldNotBeEmpty(file);
            index.ShouldContain($"(./{Path.GetFileNameWithoutExtension(file)})", customMessage: file);
        }
    }

    [Fact]
    public void the_helper_appends_the_see_line_as_the_last_line_once()
    {
        const string page = "https://bobcat.jasperfx.net/errors/some-exception";

        var once = BobcatErrorReference.AppendTo("Something broke." + Environment.NewLine, page);

        once.ShouldBe("Something broke." + Environment.NewLine + "See " + page);
        BobcatErrorReference.AppendTo(once, page).ShouldBe(once);
        BobcatErrorReference.AppendTo("Something broke.", null).ShouldBe("Something broke.");
        BobcatErrorReference.AppendTo(null, page).ShouldBe("See " + page);
        BobcatErrorReference.For("some-exception").ShouldBe(page);
    }

    private static PreflightException failedPreflight()
    {
        var results = new PreflightResults();
        results.RegisterSuccess("Docker is running");
        results.RegisterFailure("Postgres is reachable", new InvalidOperationException("Connection refused"));
        return new PreflightException(results);
    }
}
