namespace Bobcat.Xunit.Samples.Specs;

/// <summary>
/// A rule for <c>bobcat run --failed</c> to replay from the seed it broke on (bobcat#1036). It holds unless
/// <c>BOBCAT_HISTORY_PROBE=true</c> arms it, and then only a long history breaks it. The opening seed's history
/// is short, so the failing seed is a later one, and a replay starts on it.
/// <c>Bobcat.Supervisor.Tests</c>' <c>RunFailedAndRepeatTests</c> finds it by its identity.
/// </summary>
[BobcatFeature("Any account")]
public class AnyHistoryReplaySpecs
{
    public record AccountOpened(Guid AccountId);
    public record Deposited(Guid AccountId, decimal Amount);
    public record Withdrawn(Guid AccountId, decimal Amount);
    public record Account(decimal Balance, int Events);

    private static Account? evolve(Account? account, object e) => e switch
    {
        AccountOpened => new Account(0, 1),
        Deposited x => account! with { Balance = account.Balance + x.Amount, Events = account.Events + 1 },
        Withdrawn x => account! with { Balance = account.Balance - x.Amount, Events = account.Events + 1 },
        _ => account
    };

    [BobcatSpec]
    public void a_history_stays_short()
    {
        var armed = Environment.GetEnvironmentVariable("BOBCAT_HISTORY_PROBE") == "true";
        AnyHistory.StartingWith<AccountOpened>()
            .Including<Deposited>()
            .Including<Withdrawn>()
            .Histories(20)
            .FoldedBy<Account>(evolve)
            .Always("a history stays short", x => !armed || x.Events < 25);
    }
}
