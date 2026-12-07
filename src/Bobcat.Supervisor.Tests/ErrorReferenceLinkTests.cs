using Bobcat.ErrorReference;
using Shouldly;

namespace Bobcat.Supervisor.Tests;

/// <summary>
/// bobcat#931: the supervisor's public exceptions link to their pages in the Bobcat error reference, the same check
/// as core's <c>ErrorReferenceLinkTests</c>.
/// </summary>
public class ErrorReferenceLinkTests
{
    /// <summary>The page each exception links to, and whether its message carries the link as well.</summary>
    public static TheoryData<string, Exception, bool> Linked => new()
    {
        // The worker's own failure text, which a failure policy may match on
        { "worker-failure-exception", new WorkerFailureException("System.TimeoutException", "timed out"), false },
        { "worker-failure-exception", new WorkerFailureException(null, "failed"), false },
        { "worker-protocol-exception", new WorkerProtocolException("{\"code\":-32601}"), true }
    };

    [Theory]
    [MemberData(nameof(Linked))]
    public void links_to_its_page(string page, Exception ex, bool inMessage)
    {
        ErrorReferencePages.ShouldLinkTo(ex, page, inMessage);
    }

    [Fact]
    public void every_public_exception_type_in_the_supervisor_links_to_a_page()
    {
        var linked = Linked.Select(x => x.Data.Item2.GetType()).ToHashSet();

        ErrorReferencePages.PublicExceptionTypes(typeof(WorkerProtocolException).Assembly)
            .Where(x => !linked.Contains(x))
            .ShouldBeEmpty();
    }

    [Fact]
    public void a_worker_failure_keeps_the_workers_message_and_type()
    {
        var ex = new WorkerFailureException("System.TimeoutException", "timed out");

        ex.Message.ShouldBe("timed out");
        ex.ReportedType.ShouldBe("System.TimeoutException");
    }

    [Fact]
    public void a_protocol_error_says_so_then_links()
    {
        new WorkerProtocolException("boom").Message.ShouldBe(
            "The worker returned a protocol error: boom"
            + Environment.NewLine + "See https://bobcat.jasperfx.net/errors/worker-protocol-exception");
    }
}
