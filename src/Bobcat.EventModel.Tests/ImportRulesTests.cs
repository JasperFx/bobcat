using Bobcat.EventModel.Dcb;
using Bobcat.EventModel.Emlang;
using JasperFx.Events.EventModeling;
using Shouldly;

namespace Bobcat.EventModel.Tests;

/// <summary>
/// bobcat#575: the import carries Example Mapping's rules and questions (JasperFx 3.19, jasperfx#1307) where a source
/// states them, as <c>.Rule("…")</c> and <c>.Question("…")</c> on the slice, and a board example that illustrates a rule
/// claims it through its body's <c>Rule</c>.
/// </summary>
/// <remarks>
/// Which readers have them: <b>dcb.events</b> (a command's <c>conditions</c> are its rules, known by their rejection
/// message, which a rejected scenario names) and <b>ESDM</b> (a command's <c>constraints</c>, and a unit's invariant a
/// scenario of the slice names). <b>emlang</b> and the <b>EM Spec JSON</b> have neither (EM Spec's <c>comments</c> are free
/// text), and no reader has questions, so <see cref="CuratedSlice.Questions"/> is exercised with a hand-built model.
/// </remarks>
public class ImportRulesTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("bobcat-import-rules-").FullName;

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // the temp folder is the OS's to clear
        }
    }

    [Fact]
    public void a_dcb_command_s_conditions_are_its_rules_and_a_rejected_scenario_claims_the_one_that_refused()
    {
        var model = DcbPlaygroundReader.ToCurated(DcbPlaygroundReaderTests.Course, null, "Courses").Model;
        var subscribe = model.Slices.Single(x => x.Name == "SubscribeStudentToCourse");

        subscribe.Rules.ShouldBe(["Course does not exist", "Course is full"]);
        subscribe.Specifications!.Scenarios.Single(x => x.Name == "unknown course").Model!.Rule.ShouldBe("Course does not exist");
        subscribe.Specifications!.Scenarios.Where(x => x.Name != "unknown course").ShouldAllBe(x => x.Model!.Rule == null);

        var output = CSharpModelWriter.Write(model, "Courses", null, perChapter: false);
        output.Definition.ShouldContain(""".Rule("Course does not exist")""");
        output.Definition.ShouldContain(""".Rule("Course is full")""");
        output.Definition.ShouldContain("""Rule = "Course does not exist",""");
        CSharpModelWriterTests.compile(output).ShouldBeEmpty();

        // The compiled definition and the --url push build the same rules and the same example map
        var fromCode = CSharpModelWriterTests.build(output).Slices.Single(x => x.Name == "SubscribeStudentToCourse");
        var fromModel = ImportedModelMapper.ToDescriptor(model, output.Layout, output.Shapes).Slices.Single(x => x.Name == "SubscribeStudentToCourse");
        fromCode.Rules.Select(x => x.Text).ShouldBe(["Course does not exist", "Course is full"]);
        fromModel.Rules.Select(x => x.Text).ShouldBe(fromCode.Rules.Select(x => x.Text));

        foreach (var slice in new[] { fromCode, fromModel })
        {
            var map = slice.ExampleMap;
            map.Rules.Single(x => x.Text == "Course does not exist").Specifications.ShouldBe(["SubscribeStudentToCourse/unknown course"]);
            map.Rules.Single(x => x.Text == "Course is full").HasExamples.ShouldBeFalse();
            slice.RuleHotspots.ShouldHaveSingleItem().ShouldSatisfyAllConditions(
                h => h.Origin.ShouldBe(HotspotOrigin.UnclaimedRule),
                h => h.Rule.ShouldBe("Course is full"));
        }
    }

    [Fact]
    public void an_esdm_command_s_constraints_and_the_invariants_its_scenarios_name_are_its_rules()
    {
        var model = EsdmReaderTests.library();

        var lend = model.Slices.Single(x => x.Name == "LendCopy");
        lend.Rules.ShouldBe(["The member has no overdue loans.", "A copy can only be lent while it is on the shelf."], ignoreOrder: true);
        model.Slices.Single(x => x.Name == "ReserveCopy").Rules.ShouldContain("A member holds at most five copies at once.");

        // An invariant is the unit's, and ESDM says not to repeat it as a command's rule: it is a slice's rule only
        // where one of that slice's scenarios names it
        model.Slices.Where(x => x.Rules.Contains("A copy can only be lent while it is on the shelf.")).Select(x => x.Name).ShouldBe(["LendCopy"]);

        var output = CSharpModelWriter.Write(model, "Library", null, perChapter: true);
        CSharpModelWriterTests.compile(output).ShouldBeEmpty();
        var built = CSharpModelWriterTests.buildAll(output).SelectMany(x => x.Model.Slices).Single(x => x.Name == "LendCopy");
        built.ExampleMap.Rules.Single(x => x.Text == "A copy can only be lent while it is on the shelf.").Specifications
            .ShouldBe(["LendCopy/a copy already out is refused"]);
    }

    [Fact]
    public void a_question_is_written_as_question_and_reaches_the_model_as_a_question_hotspot()
    {
        var model = new ImportedEventModel
        {
            Model = "Bank",
            Slices =
            [
                new CuratedSlice
                {
                    Name = "WithdrawFunds", Pattern = "Command", Command = "WithdrawFunds", Events = ["FundsWithdrawn"],
                    Rules = ["Cannot withdraw more than the balance", " Cannot withdraw more than the balance "],
                    Questions = ["Does a pending deposit count toward the balance?"]
                }
            ]
        };

        var output = CSharpModelWriter.Write(model, "Bank", null, perChapter: false);
        output.Definition.ShouldContain(""".Rule("Cannot withdraw more than the balance")""");
        output.Definition.ShouldContain(""".Question("Does a pending deposit count toward the balance?")""");
        System.Text.RegularExpressions.Regex.Matches(output.Definition, @"\.Rule\(").Count.ShouldBe(1);
        CSharpModelWriterTests.compile(output).ShouldBeEmpty();

        var fromCode = CSharpModelWriterTests.build(output).Slices.Single();
        var fromModel = ImportedModelMapper.ToDescriptor(model, output.Layout, output.Shapes).Slices.Single();
        foreach (var slice in new[] { fromCode, fromModel })
        {
            slice.Rules.Select(x => x.Text).ShouldBe(["Cannot withdraw more than the balance"]);
            slice.Hotspots.ShouldHaveSingleItem().ShouldSatisfyAllConditions(
                h => h.Origin.ShouldBe(HotspotOrigin.Prose),
                h => h.IsQuestion.ShouldBeTrue(),
                h => h.Text.ShouldBe("Does a pending deposit count toward the balance?"));
            slice.ExampleMap.Questions.ShouldBe(["Does a pending deposit count toward the balance?"]);
        }
    }

    [Fact]
    public void a_board_with_no_rules_writes_none()
    {
        var output = CSharpModelWriter.Write(EmlangImport.ToCurated(EmlangReader.Read(AggregateInferenceTests.Shelter), "Shelter", "Shelter").Model,
            "Shelter", null, perChapter: true);

        output.DefinitionFiles.ShouldAllBe(x => !x.Content.Contains(".Rule(") && !x.Content.Contains(".Question("));
    }

    [Fact]
    public void a_reimport_adds_a_rule_the_board_now_states_and_never_reports_one_written_in_code()
    {
        var app = Path.Combine(_root, "Courses");
        import(DcbPlaygroundReaderTests.Course, app);
        string declaring(string slice) => Directory.EnumerateFiles(app, "*Model.cs", SearchOption.AllDirectories)
            .Single(x => File.ReadAllText(x).Contains($"model.Command<{slice}>()"));
        var path = declaring("DefineCourse");

        // The author states a rule of their own on DefineCourse, which the board never will
        var text = File.ReadAllText(path);
        var opener = "model.Command<DefineCourse>()";
        text.ShouldContain(opener);
        File.WriteAllText(path, text.Replace(opener, opener + "\n            .Rule(\"A course needs a capacity\")"));

        // The board gains a condition on SubscribeStudentToCourse
        var board = DcbPlaygroundReaderTests.Course.Replace(
            "\"predicate\": \"lessThan\", \"rightHandSide\": 10, \"rejection\": \"Course is full\" } ],",
            "\"predicate\": \"lessThan\", \"rightHandSide\": 10, \"rejection\": \"Course is full\" },\n"
            + "                { \"leftHandSide\": { \"projection\": \"CourseExists\", \"tags\": { \"courseId\": { \"parameterName\": \"courseId\" } } },\n"
            + "                  \"predicate\": \"equals\", \"rightHandSide\": true, \"rejection\": \"Course is closed\" } ],");
        board.ShouldContain("Course is closed");

        var writer = import(board, app);

        var merged = writer.Callouts.Single(x => x.Code == ImportCalloutCodes.MergedSliceRoles && x.Slice == "SubscribeStudentToCourse");
        merged.Roles.ShouldContain("Rule(Course is closed)");
        File.ReadAllText(declaring("SubscribeStudentToCourse")).ShouldContain(".Rule(\"Course is closed\")");
        File.ReadAllText(path).ShouldContain(".Rule(\"A course needs a capacity\")");
        writer.Callouts.ShouldNotContain(x => x.Code == ImportCalloutCodes.SliceRoleRemovedOnBoard);
    }

    private static ImportFileWriter import(string board, string app)
    {
        var model = DcbPlaygroundReader.ToCurated(board, null, "Courses").Model;
        var generated = CSharpModelWriter.Write(model, "Courses", null, perChapter: true);

        var writer = new ImportFileWriter(force: false);
        writer.WriteStubs(app, generated.StubFiles);
        writer.WriteDefinitions(app, generated.DefinitionFiles, model);
        return writer;
    }
}
