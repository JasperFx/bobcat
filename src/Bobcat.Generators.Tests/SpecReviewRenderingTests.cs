using Microsoft.CodeAnalysis;
using Shouldly;

namespace Bobcat.Generators.Tests;

/// <summary>
/// How a specification reads when it is reviewed without running: dates and parsed literals as values (bobcat#972,
/// bobcat#979), a long object as a grid under its step (bobcat#979), and the template forms for agreement, counts and
/// optional clauses (bobcat#971). The vocabulary is a referenced assembly, as WolverineFx.Bobcat is.
/// </summary>
public class SpecReviewRenderingTests
{
    private const string Vocabulary =
        """
        using System;
        using System.Threading.Tasks;
        using Bobcat;

        namespace Hotel.Vocabulary
        {
            public abstract class HotelSpec
            {
                [StepText("{TAggregate} {id} has already recorded {events}")]
                public Task GivenEvents<TAggregate>(Guid id, params object[] events) where TAggregate : class => Task.CompletedTask;

                [StepText("{events} {events:plural(is,are)} emitted")]
                public void ThenEvents(params object[] events) { }

                [StepText("there is {TAggregate:a}")]
                public void ThenAggregate<TAggregate>() { }

                [StepText("{command} is posted to \"{route}\"")]
                public Task WhenPosted(object command, string route) => Task.CompletedTask;

                [StepText("{message} is sent{destination?: to {destination}}")]
                public void ThenMessageSent(object message, string? destination = null) { }

                [StepText("{message} is scheduled {delay?:{delay} later|now}")]
                public void ThenMessageScheduled(object message, TimeSpan? delay = null) { }

                [StepText("the handler ran {count:times}")]
                public void ThenHandled(int count) { }

                [StepText("a concurrent {event} would conflict")]
                public void ThenAConcurrentEventWouldConflict(object @event) { }
            }
        }
        """;

    private const string Specs =
        """
        using System;
        using System.Globalization;
        using System.Threading.Tasks;
        using Bobcat;
        using Bobcat.Xunit;
        using Hotel;
        using Hotel.Vocabulary;

        namespace Bobcat.Xunit
        {
            public class BobcatSpecAttribute : global::Xunit.FactAttribute { }
        }

        namespace Hotel
        {
            public record RoomBooked(int RoomNumber, DateOnly Date);
            public record CheckedOut(Guid BookingId, DateTimeOffset At);
            public record Shift(TimeOnly Starts, TimeSpan Length, DateTime At, decimal Rate);
            public record BookRoom(string Email, int RoomNumber, DateOnly CheckIn, DateOnly CheckOut, string CardToken);
            public record RoomReadied(int RoomNumber, DateOnly Date, string Housekeeper, DateTimeOffset ReadiedAt);
            public record Reminder(Guid BookingId);
            public class Room { }
            public class Appointment { }
            public class Booking { }
        }

        namespace Hotel.Specs
        {
            [BobcatFeature("Rendering")]
            public class rendering_specs : HotelSpec
            {
                private static readonly Guid bk001 = Guid.Parse("6f1c3c3e-1111-4a5b-9c9d-000000000001");

                [BobcatSpec]
                public async Task dates_read_as_dates()
                {
                    await GivenEvents<Room>(bk001,
                        new RoomBooked(101, new DateOnly(2026, 8, 1)),
                        new CheckedOut(bk001, new DateTimeOffset(2026, 8, 3, 11, 0, 0, TimeSpan.Zero)));
                    ThenEvents(new RoomBooked(102, DateOnly.Parse("2026-08-01").AddDays(2)));
                }

                [BobcatSpec]
                public void parse_literals_read_as_values()
                {
                    ThenEvents(new Shift(TimeOnly.Parse("09:30"), TimeSpan.FromHours(8), DateTime.Parse("2026-08-01T09:00:00Z"), decimal.Parse("180.50")));
                    ThenEvents(new CheckedOut(Guid.Parse("0b3c2a10-2222-4a5b-9c9d-000000000002"),
                        DateTimeOffset.ParseExact("03/08/2026 11:15 -05:00", "dd/MM/yyyy HH:mm zzz", CultureInfo.InvariantCulture)));
                }

                [BobcatSpec]
                public async Task a_long_command_moves_to_a_grid()
                {
                    await WhenPosted(new BookRoom("ada@example.com", 101, new DateOnly(2026, 9, 10), new DateOnly(2026, 9, 12), "tok_visa_4242"), "/api/bookings");
                    ThenAConcurrentEventWouldConflict(new RoomReadied(101, new DateOnly(2026, 9, 10), "Grace Brewster Murray Hopper", new DateTimeOffset(2026, 9, 10, 8, 30, 0, TimeSpan.Zero)));
                }

                [BobcatSpec]
                public void templates_agree_count_and_leave_out_what_is_not_given()
                {
                    ThenEvents(new Reminder(bk001), new Reminder(bk001));
                    ThenAggregate<Appointment>();
                    ThenAggregate<Booking>();
                    ThenMessageSent(new Reminder(bk001));
                    ThenMessageSent(new Reminder(bk001), "rabbitmq://queue/reminders");
                    ThenMessageScheduled(new Reminder(bk001));
                    ThenMessageScheduled(new Reminder(bk001), TimeSpan.FromDays(3));
                    ThenHandled(1);
                    ThenHandled(3);
                }

                // bobcat#1006: a string handed to a StepTable parameter goes through the implicit conversion
                [BobcatSpec]
                public void a_constant_table_is_drawn_under_its_step() => TheGroceries("| name | price |\n| milk | 9     |");

                [Given("the following groceries")]
                internal void TheGroceries(StepTable groceries) { }

                // bobcat#1007: a value that spans lines leaves the sentence and follows it, as it does at run time
                [BobcatSpec]
                public void a_multi_line_value_follows_its_sentence() => TheShoppingList("milk\nbread\ncoffee");

                [Given("the following shopping list: {list}")]
                internal void TheShoppingList(string list) { }

                // A [StepText] in the spec project's own source is checked for BOBCAT047 with the forms it may use
                [StepText("{items:count} {items:plural(item,items)} with {note?:a note of {note}|no note}")]
                public void ThenItems(object[] items, string? note = null) { }
            }
        }
        """;

    private static readonly Lazy<MetadataReference> vocabulary = new(() =>
        MetadataReference.CreateFromImage(GeneratorHarness.CompileLibrary("Hotel.Vocabulary", Vocabulary)));

    private static GeneratorHarness.RunOutcome run()
    {
        var outcome = GeneratorHarness.Run(Specs, null, [vocabulary.Value]);
        outcome.CompilationErrors.ShouldBeEmpty();
        return outcome;
    }

    private static string prose(string id)
    {
        var review = SpecReviewTests.Read(run().GeneratedSource("BobcatSpecReview"));
        return SpecReviewTests.Prose(review.GetProperty("specs").EnumerateArray().Single(x => x.GetProperty("id").GetString() == id));
    }

    [Fact]
    public void a_date_reads_as_the_date_it_is()
    {
        prose("Rendering/dates read as dates").ShouldBe(
            """
            Rendering/dates read as dates
              Given (Given) Room #bk001 has already recorded RoomBooked(RoomNumber: 101, Date: 2026-08-01), CheckedOut(BookingId: #bk001, At: 2026-08-03 11:00 UTC)
              Then (Then) RoomBooked(RoomNumber: 102, Date: 2026-08-03) is emitted
            """);
    }

    [Fact]
    public void a_parsed_literal_reads_as_its_value_not_as_code()
    {
        prose("Rendering/parse literals read as values").ShouldBe(
            """
            Rendering/parse literals read as values
              Then (Then) Shift(Starts: 09:30, Length: 8 hours, At: 2026-08-01 09:00 UTC, Rate: 180.50) is emitted
              And (Then) CheckedOut(BookingId: #Booking, At: 2026-08-03 11:15 -05:00) is emitted
            """);
    }

    [Fact]
    public void a_long_object_moves_to_a_grid_and_its_type_stays_in_the_sentence()
    {
        prose("Rendering/a long command moves to a grid").ShouldBe(
            """
            Rendering/a long command moves to a grid
              When (When) BookRoom is posted to "/api/bookings"
                | command | values |
                | BookRoom | Email: "ada@example.com", RoomNumber: 101, CheckIn: 2026-09-10, CheckOut: 2026-09-12, CardToken: "tok_visa_4242" |
              Then (Then) a concurrent RoomReadied would conflict
                | event | values |
                | RoomReadied | RoomNumber: 101, Date: 2026-09-10, Housekeeper: "Grace Brewster Murray Hopper", ReadiedAt: 2026-09-10 08:30 UTC |
            """);
    }

    [Fact]
    public void a_template_agrees_counts_and_leaves_out_a_clause_with_nothing_to_say()
    {
        prose("Rendering/templates agree count and leave out what is not given").ShouldBe(
            """
            Rendering/templates agree count and leave out what is not given
              Then (Then) Reminder(BookingId: #bk001), Reminder(BookingId: #bk001) are emitted
              And (Then) there is an Appointment
              And (Then) there is a Booking
              And (Then) Reminder(BookingId: #bk001) is sent
              And (Then) Reminder(BookingId: #bk001) is sent to rabbitmq://queue/reminders
              And (Then) Reminder(BookingId: #bk001) is scheduled now
              And (Then) Reminder(BookingId: #bk001) is scheduled 3 days later
              And (Then) the handler ran once
              And (Then) the handler ran 3 times
            """);
    }

    [Fact]
    public void a_constant_table_handed_to_a_step_table_is_drawn_under_its_step()
    {
        var review = SpecReviewTests.Read(run().GeneratedSource("BobcatSpecReview"));
        var spec = review.GetProperty("specs").EnumerateArray()
            .Single(x => x.GetProperty("id").GetString() == "Rendering/a constant table is drawn under its step");
        var step = spec.GetProperty("steps").EnumerateArray().Single();

        step.GetProperty("text").GetString().ShouldBe("the following groceries");
        step.TryGetProperty("table", out var table).ShouldBeTrue();
        table.GetString().ShouldBe("| name | price |\n| milk | 9     |");
    }

    [Fact]
    public void a_multi_line_value_leaves_the_sentence_and_follows_it_as_at_run_time()
    {
        var review = SpecReviewTests.Read(run().GeneratedSource("BobcatSpecReview"));
        var spec = review.GetProperty("specs").EnumerateArray()
            .Single(x => x.GetProperty("id").GetString() == "Rendering/a multi line value follows its sentence");
        var step = spec.GetProperty("steps").EnumerateArray().Single();

        step.GetProperty("text").GetString().ShouldBe("the following shopping list:\nmilk\nbread\ncoffee");
        (step.TryGetProperty("values", out var values) ? values.GetArrayLength() : 0).ShouldBe(0);
    }

    [Fact]
    public void the_template_forms_name_their_arguments_for_bobcat047()
    {
        run().Result.Diagnostics.Where(x => x.Id == "BOBCAT047").ShouldBeEmpty();
    }
}
