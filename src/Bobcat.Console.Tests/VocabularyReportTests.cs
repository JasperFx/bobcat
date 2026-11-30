using System.Text.Json;
using Bobcat.Console.Specs;
using Bobcat.Runtime;
using Shouldly;
using Spectre.Console;

namespace Bobcat.Console.Tests;

/// <summary>
/// bobcat#552: what <c>bobcat vocabulary</c> prints, as a table and as JSON, with and without
/// <c>--usage</c>, and with and without recorded step durations. Over a catalogue built here, so the
/// shapes are pinned without a test host; <see cref="VocabularyCommandTests"/> drives the real tool.
/// </summary>
public class VocabularyReportTests
{
    private const string AnOrderFor = "Shipping.OrderSteps.AnOrderFor(string)";
    private const string TheOrderShips = "Shipping.OrderSteps.TheOrderShips()";
    private const string NobodyAsks = "Shipping.OrderSteps.NobodyAsksForThis()";
    private const string GivenEvents = "Bobcat.CritterStack.CritterStackSpec.GivenEvents<TAggregate>(object, params object[])";

    private static readonly SpecVocabulary vocabulary = new("Shipping.Specs",
    [
        new VocabularyHelper(AnOrderFor, "Given", "an order for {customer}", "Shipping.OrderSteps", "AnOrderFor")
        {
            Signature = "AnOrderFor(string customer)",
            Parameters = [new VocabularyParameter("customer", "string")],
            Assembly = "Shipping.Specs",
            Calls = 3,
            Specs = 2
        },
        new VocabularyHelper(TheOrderShips, "When", "the order ships", "Shipping.OrderSteps", "TheOrderShips")
        {
            Signature = "TheOrderShips()",
            Returns = "Task",
            Assembly = "Shipping.Specs",
            Calls = 1,
            Specs = 1
        },
        new VocabularyHelper(NobodyAsks, "Then", "nobody asks for this", "Shipping.OrderSteps", "NobodyAsksForThis")
        {
            Signature = "NobodyAsksForThis()",
            Assembly = "Shipping.Specs"
        },
        new VocabularyHelper(GivenEvents, "Given", "events", "Bobcat.CritterStack.CritterStackSpec", "GivenEvents")
        {
            Kind = SpecVocabulary.VocabularyKind,
            Signature = "GivenEvents<TAggregate>(object id, params object[] events)",
            Returns = "Task",
            Parameters =
            [
                new VocabularyParameter("id", "object"),
                new VocabularyParameter("events", "object[]") { Modifier = "params" }
            ],
            TypeParameters = ["TAggregate"],
            Roles = [new VocabularyRole("Aggregate", "TAggregate"), new VocabularyRole("ArrangedEvent", "events")],
            Source = SpecVocabulary.ReferenceSource,
            Assembly = "WolverineFx.Bobcat",
            Calls = 4,
            Specs = 4
        }
    ]);

    private static HelperTimings timed() => new()
    {
        Source = "/specs/obj/bobcat/helper-timings.json",
        Timestamp = new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero),
        Helpers =
        {
            [AnOrderFor] = [12, 3, 4, 40, 5],
            [TheOrderShips] = [0]
        }
    };

    private static JsonElement json(bool usage, HelperTimings? timings, IReadOnlyList<VocabularyHelper>? helpers = null)
        => JsonDocument.Parse(VocabularyReport.Json(vocabulary.Suite, helpers ?? vocabulary.Helpers, usage, timings)).RootElement;

    private static JsonElement helperNamed(JsonElement document, string id)
        => document.GetProperty("helpers").EnumerateArray().Single(x => x.GetProperty("id").GetString() == id);

    private static string table(bool usage, HelperTimings? timings)
    {
        var writer = new StringWriter();
        var console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Ansi = AnsiSupport.No,
            ColorSystem = ColorSystemSupport.NoColors,
            Out = new AnsiConsoleOutput(writer),

            // Spectre turns ANSI back on when it sees a CI server's environment (GITHUB_ACTIONS), and an
            // escape code between two words is not the text this asserts on
            Enrichment = new ProfileEnrichment { UseDefaultEnrichers = false }
        });
        console.Profile.Width = 200;

        VocabularyReport.Write(console, vocabulary.Suite, vocabulary.Helpers, usage, timings);
        return writer.ToString();
    }

    private static string rowWith(string text, string cell)
        => text.Split('\n').Single(x => x.Contains(cell)).TrimEnd();

    [Fact]
    public void the_json_lists_every_helper_with_its_text_keyword_class_and_parameters()
    {
        var document = json(usage: false, timings: null);

        document.GetProperty("suite").GetString().ShouldBe("Shipping.Specs");
        document.GetProperty("helpers").GetArrayLength().ShouldBe(4);

        var helper = helperNamed(document, AnOrderFor);
        helper.GetProperty("keyword").GetString().ShouldBe("Given");
        helper.GetProperty("text").GetString().ShouldBe("an order for {customer}");
        helper.GetProperty("class").GetString().ShouldBe("Shipping.OrderSteps");
        helper.GetProperty("method").GetString().ShouldBe("AnOrderFor");
        helper.GetProperty("kind").GetString().ShouldBe("step");
        helper.GetProperty("signature").GetString().ShouldBe("AnOrderFor(string customer)");
        helper.GetProperty("source").GetString().ShouldBe("project");
        helper.GetProperty("assembly").GetString().ShouldBe("Shipping.Specs");

        var parameter = helper.GetProperty("parameters").EnumerateArray().Single();
        parameter.GetProperty("name").GetString().ShouldBe("customer");
        parameter.GetProperty("type").GetString().ShouldBe("string");
    }

    [Fact]
    public void the_json_carries_a_shared_helpers_roles_type_parameters_and_modifiers()
    {
        var helper = helperNamed(json(usage: false, timings: null), GivenEvents);

        helper.GetProperty("kind").GetString().ShouldBe("vocabulary");
        helper.GetProperty("source").GetString().ShouldBe("reference");
        helper.GetProperty("returns").GetString().ShouldBe("Task");
        helper.GetProperty("typeParameters").EnumerateArray().Select(x => x.GetString()).ShouldBe(["TAggregate"]);
        helper.GetProperty("parameters")[1].GetProperty("modifier").GetString().ShouldBe("params");

        helper.GetProperty("roles").EnumerateArray()
            .Select(x => $"{x.GetProperty("role").GetString()}:{x.GetProperty("from").GetString()}")
            .ShouldBe(["Aggregate:TAggregate", "ArrangedEvent:events"]);

        // A signature is full of angle brackets, and the document is read by people too
        VocabularyReport.Json(vocabulary.Suite, vocabulary.Helpers, false, null).ShouldContain("GivenEvents<TAggregate>(object id");
    }

    [Fact]
    public void without_usage_the_json_says_nothing_about_calls_or_timing()
    {
        var document = json(usage: false, timings: timed());

        document.TryGetProperty("timing", out _).ShouldBeFalse();
        foreach (var helper in document.GetProperty("helpers").EnumerateArray())
        {
            helper.TryGetProperty("usage", out _).ShouldBeFalse();
        }
    }

    [Fact]
    public void usage_with_no_recorded_timing_has_calls_and_specs_and_no_p95_at_all()
    {
        var document = json(usage: true, timings: null);

        var usage = helperNamed(document, AnOrderFor).GetProperty("usage");
        usage.GetProperty("calls").GetInt32().ShouldBe(3);
        usage.GetProperty("specs").GetInt32().ShouldBe(2);

        // Absent, never zero: nothing was timed
        usage.TryGetProperty("p95Ms", out _).ShouldBeFalse();
        usage.TryGetProperty("samples", out _).ShouldBeFalse();
        document.TryGetProperty("timing", out _).ShouldBeFalse();

        helperNamed(document, NobodyAsks).GetProperty("usage").GetProperty("calls").GetInt32().ShouldBe(0);
    }

    [Fact]
    public void usage_with_recorded_timing_has_a_p95_only_for_the_helpers_a_run_timed()
    {
        var document = json(usage: true, timings: timed());

        // Nearest rank over 3, 4, 5, 12, 40
        var timedUsage = helperNamed(document, AnOrderFor).GetProperty("usage");
        timedUsage.GetProperty("p95Ms").GetInt64().ShouldBe(40);
        timedUsage.GetProperty("samples").GetInt32().ShouldBe(5);

        // Timed, and faster than a millisecond: a measured zero is a figure
        var fast = helperNamed(document, TheOrderShips).GetProperty("usage");
        fast.GetProperty("p95Ms").GetInt64().ShouldBe(0);
        fast.GetProperty("samples").GetInt32().ShouldBe(1);

        // Called four times and never timed (a vocabulary method writes its own step): none, not zero
        var untimed = helperNamed(document, GivenEvents).GetProperty("usage");
        untimed.GetProperty("calls").GetInt32().ShouldBe(4);
        untimed.TryGetProperty("p95Ms", out _).ShouldBeFalse();
        untimed.TryGetProperty("samples", out _).ShouldBeFalse();

        var timing = document.GetProperty("timing");
        timing.GetProperty("source").GetString().ShouldBe("/specs/obj/bobcat/helper-timings.json");
        timing.GetProperty("recorded").GetDateTimeOffset().ShouldBe(new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero));
    }

    [Fact]
    public void the_table_groups_helpers_by_class_and_says_where_each_class_comes_from()
    {
        var text = table(usage: false, timings: null);

        text.ShouldContain("Shipping.OrderSteps this project");
        text.ShouldContain("Bobcat.CritterStack.CritterStackSpec WolverineFx.Bobcat");

        var row = rowWith(text, "an order for {customer}");
        row.ShouldContain("Given");
        row.ShouldContain("AnOrderFor(string customer)");

        // The Event Model column is there only for a class that declares roles
        rowWith(text, "GivenEvents<TAggregate>").ShouldContain("Aggregate(TAggregate), ArrangedEvent(events)");
        text.Split('\n').Count(x => x.Contains("Event Model")).ShouldBe(1);

        text.ShouldContain("4 helpers in Shipping.Specs: 3 of its own, 1 from the vocabularies it references.");

        // No --usage, no usage columns and no word about timing
        text.ShouldNotContain("Calls");
        text.ShouldNotContain("p95");
    }

    [Fact]
    public void the_usage_table_with_no_recorded_timing_shows_calls_and_specs_and_an_empty_p95()
    {
        var text = table(usage: true, timings: null);

        text.ShouldContain("Calls");
        text.ShouldContain("Specs");
        text.ShouldContain("p95");

        // Each row ends at its counts: the p95 cell is empty, never a zero
        rowWith(text, "an order for {customer}").Split(' ', StringSplitOptions.RemoveEmptyEntries)[^2..].ShouldBe(["3", "2"]);
        rowWith(text, "nobody asks for this").Split(' ', StringSplitOptions.RemoveEmptyEntries)[^2..].ShouldBe(["0", "0"]);
        rowWith(text, "GivenEvents<TAggregate>").Split(' ', StringSplitOptions.RemoveEmptyEntries)[^2..].ShouldBe(["4", "4"]);

        text.ShouldContain("No step durations are recorded for this project, so no p95 is shown.");
    }

    [Fact]
    public void the_usage_table_with_recorded_timing_shows_a_p95_where_there_is_one_and_nothing_where_there_is_not()
    {
        var text = table(usage: true, timings: timed());

        rowWith(text, "an order for {customer}").Split(' ', StringSplitOptions.RemoveEmptyEntries)[^3..].ShouldBe(["3", "2", "40ms"]);
        rowWith(text, "the order ships").Split(' ', StringSplitOptions.RemoveEmptyEntries)[^3..].ShouldBe(["1", "1", "<1ms"]);

        // Never timed: the row ends at its counts
        rowWith(text, "nobody asks for this").ShouldEndWith(" 0");
        rowWith(text, "GivenEvents<TAggregate>").ShouldEndWith(" 4");

        text.ShouldContain("p95 is each helper's step duration, from /specs/obj/bobcat/helper-timings.json");
    }

    [Theory]
    [InlineData(null, "")]
    [InlineData(0L, "<1ms")]
    [InlineData(999L, "999ms")]
    [InlineData(1250L, "1.3s")]
    public void a_duration_reads_as_a_person_says_it(long? milliseconds, string expected)
        => VocabularyReport.Duration(milliseconds).ShouldBe(expected);

    [Fact]
    public void keyword_is_a_whole_word_class_is_a_fragment_a_repeat_ORs_and_the_two_AND()
    {
        string[] ids(string[] keywords, string[] classes)
            => VocabularyReport.Filter(vocabulary, keywords, classes).Select(x => x.Id).ToArray();

        ids([], []).Length.ShouldBe(4);
        ids(["given"], []).ShouldBe([AnOrderFor, GivenEvents]);
        ids(["Given", "When"], []).ShouldBe([AnOrderFor, TheOrderShips, GivenEvents]);
        ids([], ["ordersteps"]).ShouldBe([AnOrderFor, TheOrderShips, NobodyAsks]);
        ids(["Given"], ["CritterStack"]).ShouldBe([GivenEvents]);

        // A fragment of a keyword is not the keyword
        ids(["Giv"], []).ShouldBeEmpty();
    }
}

/// <summary>bobcat#552: step durations read out of results files, per helper, and what a later run does to them.</summary>
public class HelperTimingsTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("bobcat-helper-timings-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private string results(string name, string steps)
    {
        var path = Path.Combine(_directory, name);
        File.WriteAllText(path, $$"""{ "schemaVersion": "1.0", "scenarios": [ { "id": "F/S", "succeeded": true, "steps": [ {{steps}} ] } ] }""");
        return path;
    }

    [Fact]
    public void a_step_that_names_its_helper_and_ran_is_a_sample()
    {
        var file = results("run.json",
            """
            { "text": "an order for Acme", "helper": "Steps.AnOrderFor(string)", "durationMs": 12 },
            { "text": "an order for Initech", "helper": "Steps.AnOrderFor(string)" },
            { "text": "a marker comment", "narrative": true, "durationMs": 99 },
            { "text": "events for Order", "durationMs": 30 },
            { "text": "the order ships", "helper": "Steps.TheOrderShips()", "notRun": true }
            """);

        var timings = HelperTimings.From([file]);

        // 12ms, and one faster than a millisecond: the results file leaves a zero duration out
        timings.Helpers["Steps.AnOrderFor(string)"].ShouldBe([12, 0]);

        // A step with no helper is nobody's sample, and a planned step that never ran has no duration
        timings.Helpers.Keys.ShouldBe(["Steps.AnOrderFor(string)"]);
    }

    [Fact]
    public void p95_is_the_nearest_rank_and_null_for_a_helper_with_no_samples()
    {
        var timings = new HelperTimings { Helpers = { ["a"] = Enumerable.Range(1, 100).Select(x => (long)x).ToList(), ["b"] = [7] } };

        timings.P95("a").ShouldBe(95);
        timings.P95("b").ShouldBe(7);
        timings.P95("never ran").ShouldBeNull();
        timings.Samples("never ran").ShouldBe(0);
    }

    [Fact]
    public void a_later_run_replaces_the_helpers_it_ran_and_keeps_the_rest()
    {
        var path = Path.Combine(_directory, "obj", "bobcat", HelperTimings.FileName);

        HelperTimings.Remember(path, [results("full.json",
            """
            { "text": "a", "helper": "Steps.A()", "durationMs": 10 },
            { "text": "b", "helper": "Steps.B()", "durationMs": 20 }
            """)]);

        // A run narrowed to one feature, which never reached B
        HelperTimings.Remember(path, [results("narrowed.json",
            """{ "text": "a", "helper": "Steps.A()", "durationMs": 300 }""")]);

        var kept = HelperTimings.Read(path).ShouldNotBeNull();
        kept.Helpers["Steps.A()"].ShouldBe([300]);
        kept.Helpers["Steps.B()"].ShouldBe([20]);
        kept.Source.ShouldBe(path);
    }

    [Fact]
    public void a_run_that_timed_no_helper_leaves_the_file_alone()
    {
        var path = Path.Combine(_directory, "obj", "bobcat", HelperTimings.FileName);

        HelperTimings.Remember(path, [results("run.json", """{ "text": "a", "helper": "Steps.A()", "durationMs": 10 }""")]);
        HelperTimings.Remember(path, [results("no-helpers.json", """{ "text": "events for Order", "durationMs": 30 }""")]);
        HelperTimings.Remember(path, []);

        HelperTimings.Read(path)!.Helpers["Steps.A()"].ShouldBe([10]);
    }

    [Fact]
    public void a_results_directory_is_read_whole_and_its_schema_and_strangers_are_stepped_over()
    {
        results("one.json", """{ "text": "a", "helper": "Steps.A()", "durationMs": 10 }""");
        results("two.json", """{ "text": "a", "helper": "Steps.A()", "durationMs": 30 }""");
        File.WriteAllText(Path.Combine(_directory, Bobcat.Rendering.ResultsFile.SchemaFileName), """{ "scenarios": "not results" }""");
        File.WriteAllText(Path.Combine(_directory, "stranger.json"), "not json at all");

        var timings = HelperTimings.FromDirectory(_directory);

        timings.Helpers["Steps.A()"].OrderBy(x => x).ShouldBe([10, 30]);
        timings.Source.ShouldBe(_directory);

        HelperTimings.FromDirectory(Path.Combine(_directory, "nowhere")).IsEmpty.ShouldBeTrue();
    }

    [Fact]
    public void no_file_or_an_unreadable_one_is_no_timing()
    {
        HelperTimings.Read(Path.Combine(_directory, "missing.json")).ShouldBeNull();

        var broken = Path.Combine(_directory, "broken.json");
        File.WriteAllText(broken, "{ not json");
        HelperTimings.Read(broken).ShouldBeNull();
    }
}
