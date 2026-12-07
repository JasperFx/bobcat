using Bobcat.EventModel.Emlang;
using Bobcat.ErrorReference;
using Shouldly;

namespace Bobcat.EventModel.Tests;

/// <summary>
/// bobcat#931: Bobcat.EventModel's public exceptions link to their pages in the Bobcat error reference, the same
/// check as core's <c>ErrorReferenceLinkTests</c>.
/// </summary>
public class ErrorReferenceLinkTests
{
    /// <summary>The page each exception links to, and whether its message carries the link as well.</summary>
    public static TheoryData<string, Exception, bool> Linked => new()
    {
        { "emlang-format-exception", new EmlangFormatException("the file was empty"), true }
    };

    [Theory]
    [MemberData(nameof(Linked))]
    public void links_to_its_page(string page, Exception ex, bool inMessage)
    {
        ErrorReferencePages.ShouldLinkTo(ex, page, inMessage);
    }

    [Fact]
    public void every_public_exception_type_in_the_event_model_links_to_a_page()
    {
        var linked = Linked.Select(x => x.Data.Item2.GetType()).ToHashSet();

        ErrorReferencePages.PublicExceptionTypes(typeof(EmlangFormatException).Assembly)
            .Where(x => !linked.Contains(x))
            .ShouldBeEmpty();
    }

    [Fact]
    public void a_reader_says_what_was_wrong_then_links()
    {
        var ex = Should.Throw<EmlangFormatException>(() => EmlangReader.Read(""));

        ex.Message.ShouldBe("the file was empty"
                            + Environment.NewLine + "See https://bobcat.jasperfx.net/errors/emlang-format-exception");
    }
}
