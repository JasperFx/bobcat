using Bobcat.Engine;
using Bobcat.Engine.Verification;
using Shouldly;

namespace Bobcat.Tests.MarkerSteps;

/// <summary>
/// Issue #339: how a <c>[BobcatStep]</c> template renders against the values the helper was
/// called with.
/// </summary>
/// <remarks>
/// The measurement that produced this: 95 interception sites on a typed store vocabulary, 73 of
/// them carrying a raw placeholder, and <c>{event} is emitted</c> on the canvas sixteen times.
/// Every rule below is about a sentence on a canvas, not a debugger dump.
/// </remarks>
public class StepTextTests
{
    private static string render(string template, params (string Name, object? Value)[] arguments)
        => StepText.Render(template, arguments.Select(x => new StepArgument(x.Name, x.Value)).ToList());

    [Fact]
    public void a_type_renders_as_its_name()
    {
        // The whole reason this exists. A generic helper cannot be intercepted (CS0411), so the
        // vocabulary has to take `typeof(X)` — which is exactly what could not bind before.
        render("{event} is emitted", ("event", typeof(StepTextTests)))
            .ShouldBe("StepTextTests is emitted");
    }

    [Fact]
    public void an_object_renders_as_its_type_name_not_its_ToString()
    {
        // `new ConfirmAppointment(id)` reads as "ConfirmAppointment". A record's ToString would
        // paste its whole state into a sentence; the data belongs in a table.
        render("{command} is posted", ("command", new ConfirmAppointment(Guid.Empty)))
            .ShouldBe("ConfirmAppointment is posted");
    }

    [Fact]
    public void a_uri_renders_as_its_text()
    {
        // bobcat#668: a Uri is a value the way a Guid is
        render("{agent} runs once", ("agent", new Uri("fake://one")))
            .ShouldBe("fake://one/ runs once");
    }

    [Fact]
    public void a_type_with_its_own_ToString_renders_as_that_text()
    {
        // bobcat#668: a domain handle that wrote its own ToString has said how it reads
        render("{node} stops", ("node", new ClusterNode(2))).ShouldBe("node 2 stops");
        render("the agents settle as {placement}", ("placement", new Placement()))
            .ShouldBe("the agents settle as node 1 runs 6, node 2 runs 6");
        render("{node} stops", ("node", new NodeRecord(3))).ShouldBe("node 3 stops");
    }

    [Fact]
    public void a_ToString_that_is_no_sentence_falls_back_to_the_type_name()
    {
        render("{x} happens", ("x", new MultiLine())).ShouldBe("MultiLine happens");
        render("{x} happens", ("x", new Throwing())).ShouldBe("Throwing happens");
        render("{x} happens", ("x", new InvalidOperationException("boom"))).ShouldBe("InvalidOperationException happens");
        render("{x} happens", ("x", new PlainStruct())).ShouldBe("PlainStruct happens");
        render("{x} happens", ("x", new { Name = "a" })).ShouldStartWith("<>f__AnonymousType");
    }

    [Fact]
    public void scalars_render_as_their_values()
    {
        render("the response is {status}", ("status", 404)).ShouldBe("the response is 404");
        render("the flag is {on}", ("on", true)).ShouldBe("the flag is true");
        render("the name is {name}", ("name", "wallet")).ShouldBe("the name is wallet");
        render("the kind is {kind}", ("kind", DayOfWeek.Friday)).ShouldBe("the kind is Friday");

        // bobcat#682: an id reads as the tables beside it read it -- shortened outside a scenario
        var id = Guid.NewGuid();
        render("stream \"{id}\"", ("id", id)).ShouldBe($"stream \"{id.ToString()[..8]}…\"");
    }

    [Fact]
    public void an_id_reads_by_the_name_the_scenario_gave_it()
    {
        // bobcat#682: a Guid in a [Then("meeting {meetingId} ...")] placeholder printed raw while the tables
        // on the same spec showed #meeting
        var meeting = Guid.NewGuid();
        using var recording = ScenarioRecorder.Begin("Step text", "an id reads by its name", null, Guid.NewGuid());
        ScenarioValues.Name(meeting, "meeting");

        render("meeting {meetingId} has an attendee", ("meetingId", meeting)).ShouldBe("meeting #meeting has an attendee");
    }

    [Fact]
    public void a_duration_reads_as_words()
    {
        render("scheduled for {delay}", ("delay", TimeSpan.FromDays(5))).ShouldBe("scheduled for 5 days");
        render("after {delay}", ("delay", new TimeSpan(1, 30, 0))).ShouldBe("after 1 hour 30 minutes");
        render("after {delay}", ("delay", TimeSpan.FromMilliseconds(250))).ShouldBe("after 250 milliseconds");
        render("after {delay}", ("delay", TimeSpan.Zero)).ShouldBe("after 0 seconds");
    }

    [Fact]
    public void numbers_and_dates_are_culture_invariant()
    {
        // A step's text reaches a report, a canvas and a wire event. A decimal comma on one
        // machine would make two runs of one scenario look like two scenarios.
        var culture = Thread.CurrentThread.CurrentCulture;
        try
        {
            Thread.CurrentThread.CurrentCulture = new System.Globalization.CultureInfo("de-DE");

            render("the total is {amount}", ("amount", 1234.5m)).ShouldBe("the total is 1234.5");
            render("at {at}", ("at", new DateTime(2026, 9, 17, 8, 0, 0, DateTimeKind.Utc)))
                .ShouldBe("at 2026-09-17 08:00 UTC");
        }
        finally
        {
            Thread.CurrentThread.CurrentCulture = culture;
        }
    }

    [Fact]
    public void dates_and_times_read_as_a_reader_writes_them()
    {
        // bobcat#979: the review renders these from source the same way, so a reviewed spec reads as the run does
        render("on {on}", ("on", new DateOnly(2026, 8, 1))).ShouldBe("on 2026-08-01");
        render("at {at}", ("at", new DateTimeOffset(2026, 8, 1, 9, 0, 0, TimeSpan.Zero))).ShouldBe("at 2026-08-01 09:00 UTC");
        render("at {at}", ("at", new DateTimeOffset(2026, 8, 1, 9, 30, 15, TimeSpan.FromHours(-5)))).ShouldBe("at 2026-08-01 09:30:15 -05:00");
        render("at {at}", ("at", new DateTime(2026, 8, 1, 9, 0, 0))).ShouldBe("at 2026-08-01 09:00");
        render("at {at}", ("at", new DateTime(2026, 8, 1, 9, 0, 0, 250))).ShouldBe("at 2026-08-01 09:00:00.25");
        render("at {at}", ("at", new TimeOnly(14, 5))).ShouldBe("at 14:05");
        render("after {span}", ("span", TimeSpan.FromDays(3))).ShouldBe("after 3 days");
    }

    [Fact]
    public void a_template_agrees_with_how_many_its_argument_holds()
    {
        // bobcat#971: one event "is emitted", two "are emitted"
        render("{events} {events:plural(is,are)} emitted", ("events", new object[] { typeof(int) })).ShouldBe("Int32 is emitted");
        render("{events} {events:plural(is,are)} emitted", ("events", new object[] { typeof(int), typeof(string) }))
            .ShouldBe("Int32, String are emitted");
        render("{n} {n:plural(night,nights)}", ("n", 1)).ShouldBe("1 night");
        render("{n} {n:plural(night,nights)}", ("n", 3)).ShouldBe("3 nights");
        render("{events:count} received", ("events", new[] { 1, 2, 3 })).ShouldBe("3 received");
        render("it ran {count:times}", ("count", 1)).ShouldBe("it ran once");
        render("it ran {count:times}", ("count", 4)).ShouldBe("it ran 4 times");
    }

    [Fact]
    public void a_template_reads_a_value_with_its_article()
    {
        render("there is {aggregate:a}", ("aggregate", typeof(Appointment))).ShouldBe("there is an Appointment");
        render("there is {aggregate:a}", ("aggregate", typeof(Booking))).ShouldBe("there is a Booking");
        render("there is {aggregate:a}", ("aggregate", typeof(UserAccount))).ShouldBe("there is a UserAccount");
        render("{what:a} is due", ("what", "hourly charge")).ShouldBe("an hourly charge is due");
    }

    [Fact]
    public void an_optional_clause_renders_only_when_its_argument_has_something_to_say()
    {
        const string template = "{message} is sent{destination?: to {destination}}";
        render(template, ("message", typeof(Booking)), ("destination", null)).ShouldBe("Booking is sent");
        render(template, ("message", typeof(Booking)), ("destination", "rabbitmq://queue/reminders"))
            .ShouldBe("Booking is sent to rabbitmq://queue/reminders");

        const string scheduled = "it is scheduled {delay?:{delay} later|now}";
        render(scheduled, ("delay", null)).ShouldBe("it is scheduled now");
        render(scheduled, ("delay", TimeSpan.Zero)).ShouldBe("it is scheduled now");
        render(scheduled, ("delay", TimeSpan.FromDays(3))).ShouldBe("it is scheduled 3 days later");

        render("it fails{everyAttempt?:, on every attempt}", ("everyAttempt", true)).ShouldBe("it fails, on every attempt");
        render("it fails{everyAttempt?:, on every attempt}", ("everyAttempt", false)).ShouldBe("it fails");

        // A clause naming no argument stands as written, as a placeholder does
        render("it fails{missing?: badly}", ("other", 1)).ShouldBe("it fails{missing?: badly}");
    }

    [Fact]
    public void the_values_of_an_optional_clause_are_marked_where_they_land()
    {
        var rendered = StepText.RenderWithValues("{message} is sent{destination?: to {destination}}",
            [new StepArgument("message", typeof(Booking)), new StepArgument("destination", "queue")]);

        rendered.Text.ShouldBe("Booking is sent to queue");
        rendered.Values.Select(x => rendered.Text.Substring(x.Start, x.Length)).ShouldBe(["Booking", "queue"]);
    }

    private sealed class Appointment;
    private sealed class Booking;
    private sealed class UserAccount;

    [Fact]
    public void a_sequence_renders_as_what_is_in_it()
    {
        render("{events} are emitted", ("events", new[] { typeof(int), typeof(string) }))
            .ShouldBe("Int32, String are emitted");
    }

    [Fact]
    public void a_long_sequence_is_capped_because_a_step_is_a_sentence()
    {
        render("{events} are emitted", ("events", Enumerable.Range(1, 9).ToArray()))
            .ShouldBe("1, 2, 3, 4, 5, and 4 more are emitted");
    }

    [Fact]
    public void a_value_with_nothing_to_say_leaves_the_placeholder_standing()
    {
        // The floor: a reader can see that something was not resolved, rather than being shown a
        // blank and believing it. Null is deliberately not in this list any more (bobcat#826, below).
        render("{name} exists", ("name", "")).ShouldBe("{name} exists");
        render("{events} are emitted", ("events", Array.Empty<int>())).ShouldBe("{events} are emitted");
    }

    [Fact]
    public void a_null_argument_reads_NULL_the_way_a_null_cell_does()
    {
        // bobcat#826: the argument is present and null, which is a value the specification stated,
        // not a placeholder nothing filled. It reads as every other null in Bobcat does.
        render("the decision is {decision} at {rate}", ("decision", "Decline"), ("rate", null))
            .ShouldBe("the decision is Decline at NULL");
    }

    [Fact]
    public void a_null_argument_gets_a_span_so_a_check_named_for_it_can_fold_into_the_sentence()
    {
        // Without the span, Check("rate", …) had nowhere to land and sat as a loose "rate: NULL" line
        // under a step that still read "at {rate}".
        var rendered = StepText.RenderWithValues("the decision is {decision} at {rate}",
            [new StepArgument("decision", "Decline"), new StepArgument("rate", null)]);

        rendered.Text.ShouldBe("the decision is Decline at NULL");

        var span = rendered.Values.Single(x => x.Name == "rate");
        rendered.Text.Substring(span.Start, span.Length).ShouldBe(CellTokens.Null);
    }

    [Fact]
    public void Value_still_answers_null_for_a_null()
    {
        // A cell producer relies on this to fall back to its own description of a null (AssertionRun);
        // the NULL spelling is RenderWithValues's decision about a BOUND argument, not Value's about a
        // value.
        StepText.Value(null).ShouldBeNull();
    }

    [Fact]
    public void a_placeholder_no_argument_names_is_left_alone()
    {
        // The generator warns about this at build time (BOBCAT027); at run time it is simply
        // never substituted. This is the one case a surviving {name} means now that a null reads NULL.
        render("the {thing} is {other}", ("thing", "wallet")).ShouldBe("the wallet is {other}");

        StepText.RenderWithValues("the {thing} is {other}", [new StepArgument("thing", "wallet")])
            .Values.ShouldNotContain(x => x.Name == "other");
    }

    [Fact]
    public void a_template_with_no_arguments_is_returned_unchanged()
        => StepText.Render("the events are published", []).ShouldBe("the events are published");

    [Fact]
    public void the_recorder_overload_records_the_rendered_text()
    {
        using var recording = ScenarioRecorder.Begin("F", "S", null, Guid.NewGuid());

        using (ScenarioRecorder.Step("Then", "{event} is emitted", -1,
                   [new StepArgument("event", typeof(ConfirmAppointment))]))
        {
        }

        recording.Steps.ShouldHaveSingleItem().Text.ShouldBe("ConfirmAppointment is emitted");
    }

    private sealed record ConfirmAppointment(Guid Id);

    private sealed class ClusterNode(int number)
    {
        public override string ToString() => $"node {number}";
    }

    private sealed class Placement
    {
        public override string ToString() => "node 1 runs 6, node 2 runs 6";
    }

    // A record that writes its own ToString has said how it reads, like any other type
    private sealed record NodeRecord(int Number)
    {
        public override string ToString() => $"node {Number}";
    }

    private sealed class MultiLine
    {
        public override string ToString() => "line one\nline two";
    }

    private sealed class Throwing
    {
        public override string ToString() => throw new InvalidOperationException();
    }

    private struct PlainStruct;
}
