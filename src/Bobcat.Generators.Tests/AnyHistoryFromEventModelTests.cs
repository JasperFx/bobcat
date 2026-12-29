using Bobcat.Engine;
using JasperFx;
using JasperFx.Events.EventModeling;
using Shouldly;

namespace Bobcat.Generators.Tests;

/// <summary>
/// bobcat#1037: <c>AnyHistory.FromEventModel&lt;TAggregate&gt;()</c> takes a history's events, and what its fields hold,
/// from a real JasperFx Event Model. Core references no JasperFx, so this is the host that can prove it reads one.
/// </summary>
public class AnyHistoryFromEventModelTests
{
    public record TabOpened(Guid TabId, [Pii] string Guest, [Generated] DateTimeOffset OpenedAt);
    public record DrinkOrdered(Guid TabId, string Drink, decimal Price, string? Note);
    public record DrinkServed(Guid TabId, string Drink);
    public record TabClosed(Guid Reference);
    public record OpenTab(Guid TabId, string Guest);
    public record OrderDrink(Guid TabId, string Drink);
    public record Tab(Guid Id, string Guest, decimal Owed, bool IsClosed)
    {
        public static Tab? Evolve(Tab? tab, object e) => e switch
        {
            TabOpened x => new Tab(x.TabId, x.Guest, 0, false),
            DrinkOrdered x => tab! with { Owed = tab.Owed + x.Price },
            TabClosed => tab! with { IsClosed = true },
            _ => tab
        };
    }

    public class TabModel : EventModelDefinition
    {
        public override string Name => "Tabs";

        public override void Configure(EventModelBuilder model)
        {
            model.ForAggregate<Tab>();
            model.Command<OpenTab>().StartsStream<Tab>().Emits<TabOpened>();
            model.Command<OrderDrink>().Emits<DrinkOrdered>().Emits<DrinkServed>();
            model.Command("CloseTab").Emits<TabClosed>();

            model.Shape<TabClosed>().Field("Reference").OfType<Guid>().Identity();
            model.Shape<DrinkOrdered>().Field("Note").OfType<string>().Optional();
        }
    }

    // An aggregate no model says anything about, and one whose model never says what starts it
    public record Stray(Guid Id);

    public record LedgerOpened(Guid LedgerId);
    public record LedgerPosted(Guid LedgerId);
    public record Ledger(Guid Id);

    public class UnstartedModel : EventModelDefinition
    {
        public override string Name => "Ledgers";

        public override void Configure(EventModelBuilder model)
        {
            model.ForAggregate<Ledger>();
            model.Command("OpenLedger").Emits<LedgerOpened>();
            model.Command("Post").Emits<LedgerPosted>();
        }
    }

    public record Kennel(Guid Id);
    public record KennelBuilt(Guid KennelId);

    public class NamedOnlyModel : EventModelDefinition
    {
        public override string Name => "Kennels";

        public override void Configure(EventModelBuilder model)
        {
            model.Command("BuildKennel").StartsStream<Kennel>().Emits<KennelBuilt>();
            model.Command("BookKennel").Against<Kennel>().Emits("KennelBookedSomewhereElse");
        }
    }

    private static ScenarioRecorder.Recording record(Action action)
    {
        using var recording = ScenarioRecorder.Begin("Any", "tab", null, Guid.NewGuid());
        action();
        return recording;
    }

    [Fact]
    public void the_events_come_from_the_slices_against_the_aggregate()
    {
        var recording = record(() => AnyHistory.FromEventModel<Tab>()
            .FoldedBy<Tab>(Tab.Evolve)
            .Always("a tab never owes a negative amount", tab => tab.Owed >= 0));

        recording.GatheredFailures().ShouldBeNull();
        recording.Steps.Select(x => $"{x.Keyword} {x.Text}").ShouldBe([
            "Given any history of Tab, from the Event Model Tabs", "And any history starting with TabOpened",
            "And including any number of DrinkOrdered", "And including any number of DrinkServed",
            "And including any number of TabClosed", "Then always a tab never owes a negative amount"
        ]);
    }

    [Fact]
    public void the_models_field_shapes_decide_what_the_fields_hold()
    {
        var opened = new List<TabOpened>();
        var closed = new List<(Guid Tab, Guid Reference)>();
        var notes = new List<string?>();

        record(() => AnyHistory.FromEventModel<Tab>()
            .FoldedBy<Tab>((tab, e) =>
            {
                if (e is TabOpened o) opened.Add(o);
                if (e is TabClosed c) closed.Add((tab!.Id, c.Reference));
                if (e is DrinkOrdered d) notes.Add(d.Note);
                return Tab.Evolve(tab, e);
            })
            .Always("holds", _ => true));

        // [Pii] is a placeholder, Identity() is the stream's id whatever the field is called, Optional() may be left out
        opened.ShouldAllBe(x => x.Guest.StartsWith("pii-"));
        closed.ShouldNotBeEmpty();
        closed.ShouldAllBe(x => x.Reference == x.Tab);
        notes.ShouldContain(x => x == null);
        notes.ShouldContain(x => x != null);
    }

    [Fact]
    public void a_broken_rule_is_simplified_except_where_the_system_generates_the_value()
    {
        var failure = Should.Throw<SpecAssertionException>(() => AnyHistory.FromEventModel<Tab>()
            .FoldedBy<Tab>(Tab.Evolve)
            .Always("a tab owes nothing", tab => tab.Owed == 0)).Message;

        failure.ShouldContain("Guest: \"pii-alpha\"");
        failure.ShouldContain("Price: 1");
    }

    [Fact]
    public void including_each_and_allowing_still_work_on_top()
    {
        var recording = record(() => AnyHistory.FromEventModel<Tab>()
            .Including<LedgerPosted>()
            .Each<DrinkOrdered, decimal>(x => x.Price, random => 2 + random.Next(3))
            .FoldedBy<Tab>(Tab.Evolve)
            .Allowing((tab, e) => !tab.IsClosed)
            .Always("a tab owes at least 2 for each drink, or nothing", tab => tab.Owed == 0 || tab.Owed >= 2));

        recording.GatheredFailures().ShouldBeNull();
        recording.Steps.Select(x => x.Text).ShouldContain("including any number of LedgerPosted");
    }

    [Fact]
    public void a_model_passed_in_is_read_instead_of_the_process()
    {
        var recording = record(() => AnyHistory.FromEventModel<Tab>(new TabModel())
            .FoldedBy<Tab>(Tab.Evolve)
            .Always("holds", _ => true));

        recording.Steps[0].Text.ShouldBe("any history of Tab, from the Event Model Tabs");
    }

    [Fact]
    public void a_model_that_declares_nothing_for_the_aggregate_says_so()
        => Should.Throw<SpecCriticalException>(() => AnyHistory.FromEventModel<Stray>(new TabModel())).Message
            .ShouldBe("The Event Model 'Tabs' declares nothing for Stray: no slice is against it (ForAggregate<Stray>(), Against<Stray>()) or starts its stream (StartsStream<Stray>()).");

    [Fact]
    public void a_model_that_never_says_what_starts_the_stream_says_so()
        => Should.Throw<SpecCriticalException>(() => AnyHistory.FromEventModel<Ledger>()).Message
            .ShouldBe("The Event Model 'Ledgers' never says which event starts Ledger's stream. Mark the slice that does with .StartsStream<Ledger>(). Its slices against Ledger are OpenLedger, Post.");

    [Fact]
    public void an_event_named_only_by_a_string_nothing_declares_says_so()
        => Should.Throw<SpecCriticalException>(() => AnyHistory.FromEventModel<Kennel>(new NamedOnlyModel())).Message
            .ShouldBe("The Event Model 'Kennels' names KennelBookedSomewhereElse for Kennel, and no loaded type is called that, so no history can hold one. Declare the event by its type, .Emits<T>().");

    [Fact]
    public void anything_else_passed_as_a_model_is_refused()
        => Should.Throw<SpecCriticalException>(() => AnyHistory.FromEventModel<Tab>("Tabs")).Message
            .ShouldBe("AnyHistory.FromEventModel(...) takes an EventModelDefinition or an EventModelDescriptor, not a String.");
}
