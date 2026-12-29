using Bobcat.Engine;
using Shouldly;

namespace Bobcat.Tests;

public class AnyHistoryTests
{
    public record Opened(Guid AccountId, string Owner);
    public record Deposited(Guid AccountId, decimal Amount);
    public record Withdrawn(Guid AccountId, decimal Amount);
    public record Closed(Guid AccountId);
    public record Account(Guid Id, decimal Balance, bool IsClosed);

    public record Started(Guid CartId);
    public record Added(Guid CartId, Guid ItemId);
    public record Removed(Guid CartId, Guid ItemId);

    private static Account? evolve(Account? account, object e) => e switch
    {
        Opened x => new Account(x.AccountId, 0, false),
        Deposited x => account! with { Balance = account.Balance + x.Amount },
        Withdrawn x => account! with { Balance = account.Balance - x.Amount },
        Closed => account! with { IsClosed = true },
        _ => account
    };

    private static AnyHistoryOf<Account> anyAccount => AnyHistory.StartingWith<Opened>()
        .Including<Deposited>().Including<Withdrawn>().Including<Closed>().FoldedBy<Account>(evolve);

    private static ScenarioRecorder.Recording record(Action action)
    {
        // Closed even when the action throws: one left open is open for every test after it
        using var recording = ScenarioRecorder.Begin("Any", "history", null, Guid.NewGuid());
        action();
        return recording;
    }

    [Fact]
    public void a_rule_that_holds_is_one_passing_step()
    {
        var recording = record(() => anyAccount.Always("the account keeps its id", x => x.Id != Guid.Empty));

        recording.GatheredFailures().ShouldBeNull();
        recording.Steps.Select(x => $"{x.Keyword} {x.Text}").ShouldBe([
            "Given any history starting with Opened", "And including any number of Deposited", "And including any number of Withdrawn",
            "And including any number of Closed", "Then always the account keeps its id"
        ]);
        recording.Steps[^1].Cells.ShouldHaveSingleItem().DisplayText.ShouldBe("held for 100 histories of up to 50 events, seed 1");
    }

    [Fact]
    public void a_broken_rule_shows_the_shortest_history_with_the_simplest_values()
    {
        var recording = record(() => anyAccount.Always("the balance is never negative", x => x.Balance >= 0));

        var rule = recording.Steps[4];
        rule.Cells.ShouldHaveSingleItem().Note!.ShouldStartWith("broken by 2 events");
        recording.GatheredFailures()!.ShouldContain("BOBCAT_HISTORY_SEED=");
        var steps = rule.Children.Select(x => x.Text).ToList();
        steps.Count.ShouldBe(3);
        steps[0].ShouldStartWith("Opened(");
        steps[0].ShouldContain("Owner: \"alpha\"");
        steps[1].ShouldStartWith("Withdrawn(");
        steps[1].ShouldContain("Amount: 1)");
        steps[2].ShouldContain("Balance: -1");
    }

    [Fact]
    public void the_same_seed_breaks_the_rule_the_same_way()
    {
        string failure() => Should.Throw<SpecAssertionException>(() => anyAccount.Always("no", x => x.Balance >= 0)).Message;
        failure().ShouldBe(failure());
    }

    [Fact]
    public void the_seed_in_the_message_replays_the_failure_first()
    {
        AnyHistoryOf<Account> from(int seed) => AnyHistory.StartingWith<Opened>().Including<Deposited>().Seed(seed).FoldedBy<Account>(evolve);
        string failure(int seed) => Should.Throw<SpecAssertionException>(() => from(seed).Always("no", x => x.Balance < 9000)).Message;

        var message = failure(1);
        var seed = int.Parse(message.Split("BOBCAT_HISTORY_SEED=")[1].Split(')')[0]);
        seed.ShouldBeGreaterThan(1);
        var replayed = failure(seed);
        replayed.ShouldContain("the first history");
        replayed.Split('\n')[1..].ShouldBe(message.Split('\n')[1..]);
    }

    [Fact]
    public void a_removal_can_name_something_that_was_added()
    {
        static HashSet<Guid>? fold(HashSet<Guid>? items, object e)
        {
            if (e is Removed r && !items!.Contains(r.ItemId)) return items;
            return e switch
            {
                Started => [],
                Added a => [.. items!, a.ItemId],
                Removed => throw new InvalidOperationException("removed"),
                _ => items
            };
        }

        var message = Should.Throw<SpecAssertionException>(() => AnyHistory.StartingWith<Started>().Including<Added>().Including<Removed>()
            .FoldedBy<HashSet<Guid>>(fold).Always("nothing is removed", _ => true)).Message;

        message.ShouldContain("broken by 3 events: folding Removed threw InvalidOperationException: removed");
    }

    [Fact]
    public void every_event_belongs_to_the_stream_the_first_one_started()
        => AnyHistory.StartingWith<Started>().Including<Added>().Including<Removed>()
            .FoldedBy<Guid?>((id, e) => e switch
            {
                Started x => x.CartId,
                Added x => x.CartId == id ? id : throw new InvalidOperationException("another cart"),
                Removed x => x.CartId == id ? id : throw new InvalidOperationException("another cart"),
                _ => id
            })
            .Always("one cart", x => x != Guid.Empty);

    [Fact]
    public void an_event_that_is_not_allowed_never_happens()
        => anyAccount
            .Allowing((x, _) => !x.IsClosed)
            .Allowing((x, e) => e is not Withdrawn w || w.Amount <= x.Balance)
            .Always("the balance is never negative", x => x.Balance >= 0);

    [Fact]
    public void a_rule_hardly_any_history_reached_is_not_a_pass()
    {
        var recording = record(() => anyAccount.Allowing((_, _) => false).Always("anything", _ => true));
        recording.GatheredFailures()!.ShouldContain("proved too little");
    }

    [Fact]
    public void an_event_that_never_happened_is_named()
    {
        var recording = record(() => anyAccount.Allowing((_, e) => e is not Closed).Always("anything", _ => true));
        recording.GatheredFailures().ShouldBeNull();
        recording.Steps[^1].Cells[0].DisplayText.ShouldEndWith("; Closed never happened");
    }

    [Fact]
    public void assertions_are_a_rule_too()
    {
        var recording = record(() => anyAccount.Always("shouldly", x => x.Balance.ShouldBeGreaterThanOrEqualTo(0)));
        recording.Steps[4].Children.Count.ShouldBe(3);

        recording = record(() => anyAccount.Always("spec assert", x => { SpecAssert.Check("balance", x.Balance >= 0, true); }));
        recording.Steps[4].Children.Count.ShouldBe(3);
        recording.Steps[4].Cells.Count.ShouldBe(1);
        recording.SteplessWrongs.ShouldBeEmpty();
    }

    [Fact]
    public void each_gives_a_member_its_own_values()
        => AnyHistory.StartingWith<Opened>().Including<Deposited>().Each<Deposited, decimal>(x => x.Amount, r => r.Next(5, 8))
            .FoldedBy<decimal?>((_, e) => e is Deposited d ? d.Amount : 5)
            .Always("between 5 and 7", x => x is >= 5 and < 8);

    [Fact]
    public void each_gives_a_fresh_list_to_every_fold()
        => Should.Throw<SpecAssertionException>(() => AnyHistory.StartingWith<Batch>().Including<Added>().Each<Batch, List<string>>(x => x.Names, _ => [])
            .FoldedBy<List<string>>((list, e) =>
            {
                if (e is Batch b) return b.Names;
                list!.Add("more");
                return list;
            })
            .Always("fewer than 2", x => x.Count < 2)).Message.ShouldContain("broken by 3 events");

    [Fact]
    public void a_declared_default_is_the_value()
    {
        var before = PartialObjects.UnspecifiedValues;
        PartialObjects.UnspecifiedValues = new DeclaredDefaults().For<Priced, string>(x => x.Currency, "USD");
        try
        {
            AnyHistory.StartingWith<Priced>().FoldedBy<string>((_, e) => ((Priced)e).Currency).Always("in dollars", x => x == "USD");
        }
        finally
        {
            PartialObjects.UnspecifiedValues = before;
        }
    }

    public record Priced(string Currency);

    public enum Size { Small, Large }
    public record Address(string City, Address? Next);
    public record OrderId(Guid Value);
    public class Everything
    {
        public required OrderId OrderId { get; init; }
        public Size Size { get; set; }
        public int? Maybe { get; set; }
        public Address Address { get; set; } = null!;
        public Size[] Sizes { get; set; } = [];
        public Dictionary<string, int> Counts { get; set; } = null!;
        public DateTimeOffset At { get; set; }
        public DateOnly On { get; set; }
        public TimeSpan Took { get; set; }
        public double Ratio { get; set; }
        public byte Small { get; set; }
        public Uri? Link { get; set; }
    }

    [Fact]
    public void every_ordinary_member_type_gets_a_value()
    {
        AnyHistory.StartingWith<Everything>().FoldedBy<Everything>((_, e) => (Everything)e)
            .Always("built", x => x.Address is not null && x.Counts is not null && x.OrderId.Value != Guid.Empty && x.At.Year == 2026);

        var message = Should.Throw<SpecAssertionException>(() => AnyHistory.StartingWith<Everything>()
            .FoldedBy<Everything>((_, e) => (Everything)e).Always("small", x => !x.Sizes.Contains(Size.Large))).Message;
        message.ShouldContain("Sizes: [Large]");
        message.ShouldContain("Took: 0 seconds, Ratio: 0, Small: 0");
    }

    [Fact]
    public void an_fsharp_event_gets_its_values_too()
        => AnyHistory.StartingWith<FSharpTypes.ShipmentConfirmed>().FoldedBy<FSharpTypes.ShipmentConfirmed>((_, e) => (FSharpTypes.ShipmentConfirmed)e)
            .Always("built", x => x.OrderId is not null && x.TrackingNumber.Length > 0 && x.ShippedTo.City.Length > 0 && x.Notes is not null);

    [Fact]
    public void a_null_state_ends_the_history()
        => AnyHistory.StartingWith<Opened>().Including<Closed>()
            .FoldedBy<Account>((x, e) => e is Closed ? null : x is null ? evolve(null, e) : throw new InvalidOperationException("after the end"))
            .Always("open", x => !x.IsClosed);

    [Fact]
    public void a_list_in_an_event_is_built_afresh_for_every_fold()
    {
        // The state keeps the event's own list and adds to it, which would break a second fold of a shared one
        var message = Should.Throw<SpecAssertionException>(() => AnyHistory.StartingWith<Batch>().Including<Added>()
            .FoldedBy<List<string>>((list, e) =>
            {
                if (e is Batch b) return b.Names;
                list!.Add("more");
                return list;
            })
            .Always("fewer than 2", x => x.Count < 2)).Message;

        message.ShouldContain("broken by 2 events");
        message.ShouldEndWith("=> [\"alpha\", \"more\"]");
    }

    public record Batch(List<string> Names);

    private static string checkedWith(string? histories, string? seed, int asked = 100)
    {
        Environment.SetEnvironmentVariable(AnyHistory.HistoriesVariable, histories);
        Environment.SetEnvironmentVariable(AnyHistory.SeedVariable, seed);
        try
        {
            return record(() => AnyHistory.StartingWith<Opened>().Histories(asked).UpTo(5).FoldedBy<Account>(evolve).Always("x", _ => true))
                .Steps[^1].Cells[0].DisplayText;
        }
        finally
        {
            Environment.SetEnvironmentVariable(AnyHistory.HistoriesVariable, null);
            Environment.SetEnvironmentVariable(AnyHistory.SeedVariable, null);
        }
    }

    [Fact]
    public void the_environment_raises_the_count_and_sets_the_seed()
    {
        checkedWith("250", "42").ShouldBe("held for 250 histories of up to 5 events, seed 42");
        checkedWith("250", null, asked: 300).ShouldBe("held for 300 histories of up to 5 events, seed 1");
        checkedWith(null, "random").ShouldNotEndWith("seed 1");
        Should.Throw<SpecCriticalException>(() => checkedWith("lots", null)).Message.ShouldContain("BOBCAT_HISTORIES is 'lots'");
        Should.Throw<SpecCriticalException>(() => checkedWith(null, "x")).Message.ShouldContain("BOBCAT_HISTORY_SEED is 'x'");
    }

    // ---- bobcat#1036: the failing seed, kept and replayed ------------------------------------------

    [Fact]
    public void a_broken_rule_keeps_its_seed_on_the_recording()
    {
        var recording = record(() => anyAccount.Always("the balance is never negative", x => x.Balance >= 0));

        var seed = recording.HistorySeeds.ShouldHaveSingleItem();
        seed.Rule.ShouldBe("the balance is never negative");
        HistorySeeds.In(recording.GatheredFailures()).ShouldBe(seed.Seed);
        Bobcat.Rendering.SpecRender.FromRecording(recording).HistorySeeds.ShouldBe([seed]);
    }

    [Fact]
    public void a_rule_that_holds_keeps_no_seed()
        => record(() => anyAccount.Always("the account keeps its id", x => x.Id != Guid.Empty)).HistorySeeds.ShouldBeEmpty();

    [Fact]
    public void a_message_names_its_seed_or_none()
    {
        HistorySeeds.In("broken (after 3 that held; replay it with BOBCAT_HISTORY_SEED=-12)").ShouldBe(-12);
        HistorySeeds.In("an ordinary failure").ShouldBeNull();
        HistorySeeds.In(null).ShouldBeNull();
    }

    private static string replayedWith(IEnumerable<HistorySeedReplay> seeds, string? explicitSeed = null)
    {
        var file = Path.Combine(Path.GetTempPath(), $"bobcat-seeds-{Guid.NewGuid():n}.json");
        HistorySeeds.WriteReplay(file, seeds);
        Environment.SetEnvironmentVariable(AnyHistory.SeedsVariable, file);
        Environment.SetEnvironmentVariable(AnyHistory.SeedVariable, explicitSeed);
        try
        {
            var recording = record(() => anyAccount.Always("the balance is never negative", x => x.Balance >= 0));
            return recording.Steps[4].Cells.ShouldHaveSingleItem().Note!;
        }
        finally
        {
            Environment.SetEnvironmentVariable(AnyHistory.SeedsVariable, null);
            Environment.SetEnvironmentVariable(AnyHistory.SeedVariable, null);
            File.Delete(file);
        }
    }

    [Fact]
    public void a_replay_starts_the_rule_from_the_seed_it_broke_on()
    {
        var first = record(() => anyAccount.Always("the balance is never negative", x => x.Balance >= 0)).HistorySeeds.Single().Seed;

        var replayed = replayedWith([new HistorySeedReplay("Any/history", "the balance is never negative", first)]);
        replayed.ShouldContain("the first history");
        replayed.ShouldContain($"BOBCAT_HISTORY_SEED={first}");
    }

    [Fact]
    public void a_replay_names_its_specification_and_rule_exactly()
    {
        replayedWith([new HistorySeedReplay("Any/other", "the balance is never negative", 77)]).ShouldNotContain("SEED=77");
        replayedWith([new HistorySeedReplay("Any/history", "another rule", 77)]).ShouldNotContain("SEED=77");
    }

    [Fact]
    public void an_explicit_seed_wins_over_a_replay()
        => replayedWith([new HistorySeedReplay("Any/history", "the balance is never negative", 77)], explicitSeed: "500")
            .ShouldNotContain("SEED=77");

    [Fact]
    public void critical_means_stop()
        => Should.Throw<SpecCriticalException>(() => anyAccount.Always("x", _ => throw new SpecCriticalException("stop")));
}
