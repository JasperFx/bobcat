using System.Runtime.CompilerServices;
using System.Text.Json;
using Bobcat.EventModel.Dcb;
using Bobcat.EventModel.Emlang;
using Bobcat.EventModel.Scenarios;
using JasperFx.Events.EventModeling;
using Json.Schema;
using Shouldly;

namespace Bobcat.EventModel.Tests;

/// <summary>
/// bobcat#849: the dcb.events Playground model (<c>model/v10</c>) lowers to the DCB roles of jasperfx#1297 and to
/// the scenario model. A small model in the test pins the lowering rule by rule; the Playground's own fixtures
/// (MIT), vendored under <c>Fixtures/Import/vendored/dcb/examples</c>, prove it against what the Playground writes,
/// and <c>Fixtures/Import/boards/tool-lending.dcb.json</c>, written here to the same schema, covers the shapes those
/// fixtures do not use (entity bindings, tagged boundary reads, fan-out and nested tag operands, events only a
/// projection folds, number, object and list values, a model with no projection scenarios). bobcat#897 replaced
/// the nine dcb.events documentation examples (CC BY-SA 4.0) with these. Every file there is untrusted data: read,
/// never executed.
/// </summary>
public class DcbPlaygroundReaderTests
{
    private static string fixtures([CallerFilePath] string path = "")
        => Path.Combine(Path.GetDirectoryName(path)!, "Fixtures", "Import");

    private static string vendored() => Path.Combine(fixtures(), "vendored", "dcb");

    /// <summary>A model by its path under <c>Fixtures/Import</c>.</summary>
    private static string example(string name) => Path.Combine(fixtures(), name);

    public static TheoryData<string> Examples => new(
        Directory.GetFiles(Path.Combine(vendored(), "examples"), "*.dcb.json")
            .Concat(Directory.GetFiles(Path.Combine(fixtures(), "boards"), "*.dcb.json"))
            .Select(x => Path.GetRelativePath(fixtures(), x).Replace('\\', '/'))
            .OrderBy(x => x, StringComparer.Ordinal));

    private static readonly Lazy<JsonSchema> schema = new(() => JsonSchema.FromFile(Path.Combine(vendored(), "dcb-model.schema.json")));

    /// <summary>A course with a capacity and students subscribing to it: the dcb.events opening example, cut down.</summary>
    internal const string Course =
        """
        {
          "$schema": "https://dcb.events/schemas/model/v10.json",
          "dcbModelVersion": "10.1",
          "name": "Course subscriptions",
          "customTypeDefinitions": [
            { "name": "CourseId", "schema": { "type": "string" }, "isTag": true },
            { "name": "StudentId", "schema": { "type": "string" }, "isTag": true },
            { "name": "Capacity", "schema": { "type": "integer", "minimum": 1 } }
          ],
          "eventDefinitions": [
            { "name": "CourseDefined", "properties": [
                { "name": "courseId", "propertyType": "CourseId", "isOptional": false, "isList": false },
                { "name": "capacity", "propertyType": "Capacity", "isOptional": false, "isList": false } ],
              "tags": ["courseId"] },
            { "name": "StudentSubscribedToCourse", "properties": [
                { "name": "courseId", "propertyType": "CourseId", "isOptional": false, "isList": false },
                { "name": "studentId", "propertyType": "StudentId", "isOptional": false, "isList": false } ],
              "tags": ["courseId", "studentId"] }
          ],
          "entityDefinitions": [],
          "projectionDefinitions": [
            { "name": "CourseExists", "tags": [ { "name": "courseId", "tagType": "CourseId" } ], "valueType": "boolean", "isList": false,
              "initialValue": false, "handlers": [ { "event": "CourseDefined", "operation": "set", "value": true } ] },
            { "name": "CourseSubscriptionCount", "tags": [ { "name": "courseId", "tagType": "CourseId" } ], "valueType": "integer", "isList": false,
              "initialValue": 0, "handlers": [ { "event": "StudentSubscribedToCourse", "operation": "increment", "value": 1 } ] },
            { "name": "TotalCourses", "tags": [], "valueType": "integer", "isList": false,
              "initialValue": 0, "handlers": [ { "event": "CourseDefined", "operation": "increment", "value": 1 } ] }
          ],
          "commandDefinitions": [
            { "name": "DefineCourse", "feature": "Course management",
              "properties": [
                { "name": "courseId", "propertyType": "CourseId", "isOptional": false, "isList": false },
                { "name": "capacity", "propertyType": "Capacity", "isOptional": false, "isList": false } ],
              "boundary": [ { "alias": "total", "projection": "TotalCourses" } ],
              "conditions": [
                { "leftHandSide": { "projection": "CourseExists", "tags": { "courseId": { "parameterName": "courseId" } } },
                  "predicate": "equals", "rightHandSide": false, "rejection": "Course already exists" } ],
              "publishes": [ { "name": "CourseDefined", "parameters": { "courseId": { "parameterName": "courseId" }, "capacity": { "parameterName": "capacity" } } } ] },
            { "name": "SubscribeStudentToCourse", "feature": "Subscriptions",
              "properties": [
                { "name": "courseId", "propertyType": "CourseId", "isOptional": false, "isList": false },
                { "name": "studentId", "propertyType": "StudentId", "isOptional": false, "isList": false } ],
              "boundary": [],
              "conditions": [
                { "leftHandSide": { "projection": "CourseExists", "tags": { "courseId": { "parameterName": "courseId" } } },
                  "predicate": "equals", "rightHandSide": true, "rejection": "Course does not exist" },
                { "leftHandSide": { "projection": "CourseSubscriptionCount", "tags": { "courseId": { "parameterName": "courseId" } } },
                  "predicate": "lessThan", "rightHandSide": 10, "rejection": "Course is full" } ],
              "publishes": [ { "name": "StudentSubscribedToCourse", "parameters": { "courseId": { "parameterName": "courseId" }, "studentId": { "parameterName": "studentId" } } } ] }
          ],
          "scenarioDefinitions": [
            { "id": "s1", "command": "SubscribeStudentToCourse",
              "given": [ { "event": "CourseDefined", "data": { "courseId": "c1", "capacity": 10 } } ],
              "when": { "arguments": { "courseId": "c1", "studentId": "s1" } },
              "then": { "outcome": "published", "events": [ { "type": "StudentSubscribedToCourse", "data": { "courseId": "c1", "studentId": "s1" } } ] } },
            { "id": "s2", "name": "unknown course", "command": "SubscribeStudentToCourse",
              "given": [],
              "when": { "arguments": { "courseId": "c1", "studentId": "s1" } },
              "then": { "outcome": "rejected", "events": [], "rejection": "Course does not exist" } },
            { "id": "s3", "command": "DefineCourse",
              "given": [ { "event": "CourseDefined", "data": { "courseId": "c1", "capacity": 10 } } ],
              "when": { "arguments": { "courseId": "c1", "capacity": 10 } },
              "then": { "outcome": "published", "events": [] } }
          ],
          "projectionScenarioDefinitions": [
            { "id": "p1", "projection": "CourseSubscriptionCount", "tags": { "courseId": { "tagType": "CourseId", "tagValue": "c1" } },
              "given": [ { "event": "StudentSubscribedToCourse", "data": { "courseId": "c1", "studentId": "s1" } } ], "then": 1 }
          ]
        }
        """;

    private static ImportedEventModel course() => DcbPlaygroundReader.ToCurated(Course, null, "Courses").Model;

    [Fact]
    public void the_sniffer_knows_the_envelope()
    {
        EventModelFileSniffer.Sniff(Course).ShouldBe(EventModelFileKind.DcbPlayground);
        EventModelFileSniffer.Sniff("""{ "$schema": "https://dcb.events/schemas/model/v10.json", "name": "x" }""").ShouldBe(EventModelFileKind.DcbPlayground);
        EventModelFileSniffer.Sniff("""{ "slices": [] }""").ShouldBe(EventModelFileKind.EventModelersConfig);
    }

    [Fact]
    public void tag_types_become_the_models_tag_catalogue_with_their_value_type()
    {
        var model = course();

        model.Model.ShouldBe("CourseSubscriptions");
        model.Tags.ShouldBe(new Dictionary<string, string?> { ["courseId"] = "string", ["studentId"] = "string" });
    }

    [Fact]
    public void a_command_is_a_dcb_slice_in_its_feature_with_tagged_events_reads_and_rejections()
    {
        var model = course();
        var subscribe = model.Slices.Single(x => x.Name == "SubscribeStudentToCourse");

        subscribe.Dcb.ShouldBeTrue();
        subscribe.Pattern.ShouldBe("Command");
        subscribe.Chapter.ShouldBe("Subscriptions");
        subscribe.Events.ShouldBe(["StudentSubscribedToCourse"]);
        subscribe.EventTags["StudentSubscribedToCourse"].ShouldBe(["courseId", "studentId"]);
        subscribe.RejectionReasons.ShouldBe(["Course does not exist", "Course is full"]);

        // Each projection a condition reads, by the tag the command member supplies
        subscribe.Reads.Select(x => (x.Kind, x.Type, x.Tag, x.Member)).ShouldBe([
            ("Projection", "CourseExists", "courseId", "courseId"),
            ("Projection", "CourseSubscriptionCount", "courseId", "courseId")]);
        subscribe.ReadsFrom.ShouldBe(["CourseExists", "CourseSubscriptionCount"]);

        // The command's fields are typed from the value types, a tag field knowing its tag
        var command = subscribe.Elements["SubscribeStudentToCourse"];
        command.DeclaredFields["courseId"].ShouldSatisfyAllConditions(f => f.Type.ShouldBe("string"), f => f.Tag.ShouldBe("courseId"));
        model.Slices.Single(x => x.Name == "DefineCourse").Elements["DefineCourse"].DeclaredFields["capacity"].Type.ShouldBe("int");
    }

    [Fact]
    public void a_boundary_read_carries_the_events_it_selects_into_of()
    {
        // bobcat#976: the Playground's query for a read is "tag IN … AND type IN (handled events)"
        var subscribe = course().Slices.Single(x => x.Name == "SubscribeStudentToCourse");
        subscribe.Reads.Select(x => (x.Type, string.Join(",", x.EventTypes))).ShouldBe([
            ("CourseExists", "CourseDefined"),
            ("CourseSubscriptionCount", "StudentSubscribedToCourse")]);

        var output = CSharpModelWriter.Write(course(), "Courses", null, perChapter: false);
        // Straight after the tag binding it narrows, as JasperFx's Of() reads it
        var calls = output.Definition.Split('\n').Select(x => x.Trim()).ToList();
        var exists = calls.IndexOf(".Reads<CourseExists>()");
        calls.Skip(exists + 1).Take(2).ShouldBe([""".By("courseId", "CourseId")""", ".Of<CourseDefined>()"]);
        calls.ShouldContain(".Of<StudentSubscribedToCourse>()");
        CSharpModelWriterTests.compile(output).ShouldBeEmpty();

        // The declared narrowing reaches the descriptor, from the code and from the model alike
        var read = CSharpModelWriterTests.build(output).Slices.Single(x => x.Name == "SubscribeStudentToCourse")
            .Reads.Single(x => x.Type.Name == "CourseSubscriptionCount");
        read.EventTypes.Select(x => x.Name).ShouldBe(["StudentSubscribedToCourse"]);
    }

    [Fact]
    public void an_entity_read_selects_the_events_of_every_projection_it_binds()
    {
        var model = DcbPlaygroundReader.ToCurated(File.ReadAllText(example("boards/tool-lending.dcb.json")), null, "ToolLending").Model;
        var reads = model.Slices.SelectMany(x => x.Reads).Where(x => x.Kind == "Model").ToList();

        reads.ShouldNotBeEmpty();
        reads.ShouldAllBe(x => x.EventTypes.Count > 0);
    }

    [Fact]
    public void a_projection_with_no_tags_is_an_untagged_projection_of_the_command_that_reads_it()
    {
        var define = course().Slices.Single(x => x.Name == "DefineCourse");

        define.UntaggedProjections.ShouldBe(["TotalCourses"]);
        define.Reads.ShouldAllBe(x => x.Type != "TotalCourses");
    }

    [Fact]
    public void a_projection_is_a_view_slice_folding_the_events_its_handlers_name()
    {
        var count = course().Slices.Single(x => x.Name == "CourseSubscriptionCount");

        count.Pattern.ShouldBe("View");
        count.ReadModels.ShouldBe(["CourseSubscriptionCount"]);
        count.ConsumedEvents.ShouldBe(["StudentSubscribedToCourse"]);
        var readModel = count.Elements["CourseSubscriptionCount"];
        readModel.DeclaredFields["courseId"].ShouldSatisfyAllConditions(f => f.Identity.ShouldBeTrue(), f => f.Tag.ShouldBe("courseId"));
        readModel.DeclaredFields["value"].Type.ShouldBe("int");
    }

    [Fact]
    public void scenarios_lower_to_given_when_then_with_a_refusal_and_with_nothing()
    {
        var model = course();
        var subscribe = model.Slices.Single(x => x.Name == "SubscribeStudentToCourse").Specifications!.Scenarios;

        var happy = subscribe.Single(x => x.Name.StartsWith("publishes", StringComparison.Ordinal)).Model!;
        happy.GivenEvents.Single().ShouldSatisfyAllConditions(
            g => g.Event.ShouldBe("CourseDefined"),
            g => g.Values["capacity"].ShouldBe("10"),
            g => g.Tags.ShouldBe(new Dictionary<string, string> { ["courseId"] = "c1" }));
        happy.Act.ShouldBeOfType<MessageReceived>().Values["studentId"].ShouldBe("s1");
        happy.Outcomes.Single().ShouldBeOfType<EventEmitted>().Tags.ShouldBe(new Dictionary<string, string> { ["courseId"] = "c1", ["studentId"] = "s1" });

        var refused = subscribe.Single(x => x.Name == "unknown course").Model!;
        refused.Refuses.ShouldBeTrue();
        refused.Outcomes.Single().ShouldBeOfType<Refusal>().Reason.ShouldBe("Course does not exist");

        var nothing = model.Slices.Single(x => x.Name == "DefineCourse").Specifications!.Scenarios.Single().Model!;
        nothing.Name.ShouldBe("nothing happens");
        nothing.Outcomes.Single().ShouldBeOfType<NothingEmitted>();

        // The element-naming shape is there too, for the writer that still reads it
        subscribe.Single(x => x.Name == "unknown course").Source.ShouldNotBeNull().Then.Single().Kind.ShouldBe(EmlangElementKind.Error);
    }

    [Fact]
    public void a_projection_scenario_asserts_what_the_projection_folds_to()
    {
        var count = course().Slices.Single(x => x.Name == "CourseSubscriptionCount").Specifications!.Scenarios.Single();

        count.Name.ShouldBe("folds to 1");
        var outcome = count.Model!.Outcomes.Single().ShouldBeOfType<ReadModelOutcome>();
        outcome.Values.ShouldBe(new Dictionary<string, string> { ["courseId"] = "c1", ["value"] = "1" });
        count.Model!.Act.ShouldBeNull();
    }

    [Fact]
    public void the_generated_definition_declares_the_tags_reads_and_refusals_and_round_trips()
    {
        var model = course();
        var output = CSharpModelWriter.Write(model, "Courses", null, perChapter: false);

        output.Definition.ShouldContain("""model.Tag("courseId", typeof(string));""");
        output.Definition.ShouldContain(""".Emits<StudentSubscribedToCourse>()""");
        output.Definition.ShouldContain(""".TaggedBy("courseId")""");
        output.Definition.ShouldContain(""".Reads<CourseExists>()""");
        output.Definition.ShouldContain(""".By("courseId", "CourseId")""");
        output.Definition.ShouldContain(""".UntaggedProjection<TotalCourses>()""");
        output.Definition.ShouldContain(""".Refuses("Course is full")""");

        CSharpModelWriterTests.compile(output).ShouldBeEmpty();

        var fromCode = CSharpModelWriterTests.build(output);
        var fromModel = ImportedModelMapper.ToDescriptor(model, output.Layout, output.Shapes);
        describe(fromCode).ShouldBe(describe(fromModel));

        var subscribe = fromCode.Slices.Single(x => x.Name == "SubscribeStudentToCourse");
        subscribe.RejectionReasons.ShouldBe(["Course does not exist", "Course is full"]);
        subscribe.Reads.Count.ShouldBe(2);

        // The boundary is derived from the reads, never declared: one term per tag, folding the projections' events
        var boundary = fromCode.BoundaryQueryFor(subscribe);
        boundary.Terms.Single().Tag.ShouldBe("courseId");
        boundary.Terms.Single().EventTypes.Select(x => x.Name).ShouldBe(["CourseDefined", "StudentSubscribedToCourse"], ignoreOrder: true);
    }

    [Fact]
    public void the_aggregate_inference_leaves_a_dcb_slice_alone()
    {
        var result = DcbPlaygroundReader.ToCurated(Course, null, "Courses");

        result.Callouts.ShouldBeEmpty();
        result.Model.Slices.ShouldAllBe(x => x.Aggregates.Count == 0 && x.StartsStream == null);
    }

    /// <summary>
    /// bobcat#897: the authored model exists for the reader paths the Playground's fixtures do not take, so it pins
    /// them by name rather than only importing cleanly.
    /// </summary>
    [Fact]
    public void the_authored_model_takes_the_paths_the_playground_fixtures_do_not()
    {
        var model = DcbPlaygroundReader.ToCurated(File.ReadAllText(example("boards/tool-lending.dcb.json"))).Model;
        IEnumerable<(string, string, string, string?)> reads(string slice)
            => model.Slices.Single(x => x.Name == slice).Reads.Select(x => (x.Kind, x.Type, x.Tag, x.Member));

        // An entity binding is a decider-model read by the identity tag, defaulted from the entity's name or declared
        reads("RegisterTool").ShouldBe([("Model", "Tool", "toolId", "toolId")]);
        var tool = model.Slices.Single(x => x.Name == "RegisterTool").Elements["Tool"];
        tool.Identities.ShouldBe(["toolId"]);
        tool.DeclaredFields["condition"].Type.ShouldBe("string");
        var member = model.Slices.Single(x => x.Name == "BorrowTool").Elements["Member"];
        member.Identities.ShouldBe(["member"]);
        member.DeclaredFields["member"].Tag.ShouldBe("memberId");
        member.DeclaredFields["borrowed"].Many.ShouldBeTrue();

        // A tagged projection in the boundary, an untagged one beside it, and a read in a condition
        reads("BorrowTool").ShouldBe([
            ("Projection", "ToolLent", "toolId", "toolId"),
            ("Model", "Member", "memberId", "memberId"),
            ("Projection", "ToolConditionOf", "toolId", "toolId")]);
        model.Slices.Single(x => x.Name == "BorrowTool").UntaggedProjections.ShouldBe(["PartsOnOrder"]);

        // A tag given by an alias, by a nested read, or once per list element names no command member
        reads("ReturnTool").ShouldBe([
            ("Projection", "ToolHolder", "toolId", "toolId"),
            ("Projection", "MemberBorrowedTools", "memberId", null),
            ("Projection", "MemberHoursSince", "memberId", null)]);
        reads("OrderParts").ShouldBe([("Projection", "ToolConditionOf", "toolId", null)]);
        model.Slices.Single(x => x.Name == "ReturnTool").Chapter.ShouldBeNull();

        // An event no command emits is described by the projection that folds it
        var condition = model.Slices.Single(x => x.Name == "ToolConditionOf");
        condition.ConsumedEvents.ShouldBe(["ToolRegistered", "ToolInspected"]);
        condition.Elements.ShouldContainKey("ToolInspected");

        // Scalar value types by their primitive, a composite as a record, a list as many
        var borrowed = model.Slices.Single(x => x.Name == "BorrowTool").Elements["ToolBorrowed"];
        borrowed.DeclaredFields["hours"].Type.ShouldBe("decimal");
        model.Slices.Single(x => x.Name == "ReturnTool").Elements["ReturnTool"].DeclaredFields["note"]
            .ShouldSatisfyAllConditions(f => f.Type.ShouldBe("string"), f => f.Optional.ShouldBeTrue());
        model.Slices.Single(x => x.Name == "OrderParts").Elements["OrderParts"].DeclaredFields["parts"].ShouldSatisfyAllConditions(
            f => f.Type.ShouldBe("Part"),
            f => f.Many.ShouldBeTrue(),
            f => f.Subfields.Single(x => x.Name == "toolId").Tag.ShouldBe("toolId"));
        model.Slices.Single(x => x.Name == "MemberHoursSince").Elements["MemberHoursSince"].DeclaredFields["value"].Type.ShouldBe("decimal");

        // Scenario values: a boolean, a number, an object and a list, in the act and in what was given
        ScenarioModel scenario(string slice, string name)
            => model.Slices.Single(x => x.Name == slice).Specifications!.Scenarios.Single(x => x.Model!.SourceId == name).Model!;
        var borrow = scenario("BorrowTool", "borrow-1").Act.ShouldBeOfType<MessageReceived>();
        borrow.Values["express"].ShouldBe("true");
        borrow.Values["hours"].ShouldBe("2.5");
        scenario("ReturnTool", "return-1").Act.ShouldBeOfType<MessageReceived>().Values["note"].ShouldContain("handle is loose");
        scenario("ReturnTool", "return-2").GivenEvents[2].Values["note"].ShouldContain("\"comment\"");
        scenario("OrderParts", "order-2").GivenEvents[1].Values["parts"].ShouldContain("\"quantity\": 2");
    }

    // ---- the fixtures ----------------------------------------------------------------------------

    /// <summary>
    /// Where a published model and the Playground's schema disagree, by instance location: the one place a fixture
    /// says something the schema does not admit, and a value the schema does admit in its place. Recorded rather than
    /// papered over, so a schema revision (or a refreshed fixture) that closes it fails this test and the entry goes.
    /// </summary>
    private static readonly Dictionary<string, (string Location, string Admitted)> knownDeviations = new(StringComparer.Ordinal)
    {
        // `require ProjectStatus(projectId) == null else reject …`: a condition comparing with null, which
        // CommandOperand does not admit (the schema's way to say it is the unary `isEmpty`)
        ["vendored/dcb/examples/developer-hours.dcb.json"] = ("/commandDefinitions/0/conditions/0/rightHandSide", "\"\""),
    };

    [Theory]
    [MemberData(nameof(Examples))]
    public void every_example_validates_against_the_playgrounds_schema(string name)
    {
        var document = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(example(name)))!;
        var options = new EvaluationOptions { OutputFormat = OutputFormat.List };

        if (knownDeviations.TryGetValue(name, out var deviation))
        {
            // As published it fails; with the one deviant value replaced it is the schema's model and nothing else
            schema.Value.Evaluate(JsonSerializer.SerializeToElement(document), options).IsValid.ShouldBeFalse($"{name}: the known deviation at {deviation.Location} no longer fails validation, so drop it from knownDeviations");

            var segments = deviation.Location.Split('/', StringSplitOptions.RemoveEmptyEntries);
            var parent = segments.SkipLast(1).Aggregate(document, (node, segment) => int.TryParse(segment, out var index) ? node![index]! : node![segment]!);
            parent!.AsObject().ContainsKey(segments[^1]).ShouldBeTrue($"{name}: nothing at {deviation.Location}");
            parent.AsObject()[segments[^1]] = System.Text.Json.Nodes.JsonNode.Parse(deviation.Admitted);
        }

        var result = schema.Value.Evaluate(JsonSerializer.SerializeToElement(document), options);
        result.IsValid.ShouldBeTrue($"{name}: {string.Join("; ", result.Details.Where(x => x.Errors is { Count: > 0 }).Select(x => $"{x.InstanceLocation}: {string.Join(", ", x.Errors!.Values)}"))}");
    }

    [Theory]
    [MemberData(nameof(Examples))]
    public void every_example_imports_to_stubs_that_compile_with_a_derived_boundary_per_command(string name)
    {
        var json = File.ReadAllText(example(name));
        EventModelFileSniffer.Sniff(json).ShouldBe(EventModelFileKind.DcbPlayground);

        var result = DcbPlaygroundReader.ToCurated(json, null, "Example");
        var model = result.Model;
        model.Slices.ShouldContain(x => x.Pattern == "Command");

        var output = CSharpModelWriter.Write(model, "Example", null, perChapter: true);
        CSharpModelWriterTests.compile(output).ShouldBeEmpty(name);

        var descriptor = ImportedModelMapper.ToDescriptor(model, output.Layout, output.Shapes);
        foreach (var slice in model.Slices.Where(x => x.Pattern == "Command"))
        {
            var declared = descriptor.Slices.Single(x => x.Name == slice.Name);
            declared.Pattern.ShouldBe(SlicePattern.Command);
            declared.AggregateTypes.ShouldBeEmpty();

            // A command that reads anything by tag has a boundary JasperFx can derive; one that reads nothing by tag
            // (a global counter, an untagged projection) has none to derive, which is also the model's answer
            if (slice.Reads.Count > 0) descriptor.BoundaryQueryFor(declared).Terms.ShouldNotBeEmpty($"{name}: {slice.Name}");
            else (slice.UntaggedProjections.Count > 0 || slice.ReadsFrom.Count == 0).ShouldBeTrue($"{name}: {slice.Name} reads nothing by tag");
        }

        // The compiled definitions say the same as the mapper, every slice
        var built = CSharpModelWriterTests.buildAll(output).SelectMany(x => x.Model.Slices).ToList();
        built.Select(x => x.Name).ShouldBe(descriptor.Slices.Select(x => x.Name), ignoreOrder: true);
        foreach (var slice in built)
        {
            var mapped = descriptor.Slices.Single(x => x.Name == slice.Name);
            slice.RejectionReasons.ShouldBe(mapped.RejectionReasons);
            slice.Reads.Count.ShouldBe(mapped.Reads.Count, $"{name}: {slice.Name}");
            slice.EventTags.Select(x => x.Event.Name).ShouldBe(mapped.EventTags.Select(x => x.Event.Name), ignoreOrder: true);
        }
    }

    [Theory]
    [MemberData(nameof(Examples))]
    public void every_example_scenario_lowers_to_the_scenario_model(string name)
    {
        var json = File.ReadAllText(example(name));
        using var document = JsonDocument.Parse(json);
        var expected = document.RootElement.GetProperty("scenarioDefinitions").GetArrayLength()
                       + (document.RootElement.TryGetProperty("projectionScenarioDefinitions", out var p) ? p.GetArrayLength() : 0);

        var model = DcbPlaygroundReader.ToCurated(json, null, "Example").Model;
        var scenarios = model.Slices.SelectMany(x => x.Specifications?.Scenarios ?? []).ToList();

        scenarios.Count.ShouldBe(expected, name);
        foreach (var scenario in scenarios)
        {
            scenario.Model.ShouldNotBeNull();
            scenario.Model!.Outcomes.ShouldNotBeEmpty($"{name}: {scenario.Name}");
            scenario.Source.ShouldNotBeNull();
        }

        // A rejected scenario names a reason its command declares
        foreach (var slice in model.Slices.Where(x => x.Pattern == "Command"))
        {
            foreach (var refusal in (slice.Specifications?.Scenarios ?? []).SelectMany(x => x.Model!.Outcomes).OfType<Refusal>())
            {
                slice.RejectionReasons.ShouldContain(refusal.Reason, $"{name}: {slice.Name}");
            }
        }
    }

    private static IReadOnlyList<string> describe(EventModelDescriptor descriptor)
        => descriptor.Slices.OrderBy(x => x.Name, StringComparer.Ordinal).Select(x => string.Join(" | ",
                $"slice={x.Name}",
                $"pattern={x.Pattern}",
                $"decider={x.DeciderModel?.Name}",
                $"emits={string.Join(",", x.EmittedEvents.Select(e => e.Name))}",
                $"tags={string.Join(";", x.EventTags.Select(t => $"{t.Event.Name}:{string.Join(",", t.Tags)}"))}",
                $"reads={string.Join(";", x.Reads.OrderBy(r => r.Type.Name).Select(r => $"{r.Kind}:{r.Type.Name}:{r.Tag}:{r.Member}:[{string.Join(",", r.EventTypes.Select(e => e.Name))}]"))}",
                $"readsFrom={string.Join(",", x.ReadsFrom.Select(r => r.Name).OrderBy(n => n))}",
                $"untagged={string.Join(",", x.UntaggedProjections.Select(u => u.Name))}",
                $"refuses={string.Join(";", x.RejectionReasons)}"))
            .Prepend($"tags={string.Join(",", descriptor.Tags.OrderBy(t => t.Name).Select(t => $"{t.Name}:{t.InnerType?.Name}"))}")
            .ToList();
}
