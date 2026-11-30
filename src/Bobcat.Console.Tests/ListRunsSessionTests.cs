using Bobcat.Console;
using Shouldly;

namespace Bobcat.Console.Tests;

/// <summary>
/// bobcat#881: <c>list-runs --session</c> asks the console for one agent session's runs, through the
/// same query parameter <c>/api/agent/runs</c> reads.
/// </summary>
public class ListRunsSessionTests
{
    [Fact]
    public void without_a_session_it_asks_for_every_run()
    {
        ListRunsCommand.PathFor(new ListRunsInput()).ShouldBe("/api/agent/runs");
    }

    [Fact]
    public void a_session_narrows_the_query_to_that_session_s_runs()
    {
        ListRunsCommand.PathFor(new ListRunsInput { SessionFlag = "cd187946-6842-4c6a-8b4d-15c853151017" })
            .ShouldBe("/api/agent/runs?session=cd187946-6842-4c6a-8b4d-15c853151017");
    }

    [Fact]
    public void a_session_is_escaped_into_the_query()
    {
        ListRunsCommand.PathFor(new ListRunsInput { SessionFlag = "agent a&b" })
            .ShouldBe("/api/agent/runs?session=agent%20a%26b");
    }
}
