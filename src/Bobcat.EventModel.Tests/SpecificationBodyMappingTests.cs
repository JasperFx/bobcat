using System.Text.Json;
using System.Text.Json.Serialization;
using Bobcat.EventModel.Emlang;
using Bobcat.EventModel.Scenarios;
using JasperFx.Events.EventModeling;
using Shouldly;

namespace Bobcat.EventModel.Tests;

/// <summary>
/// bobcat#861: a board example (<see cref="ScenarioModel"/>) maps one to one onto JasperFx's
/// <see cref="SpecificationBody"/> (jasperfx#1300), the import writes it into the definition as
/// <c>LinksToSpecification(identity, body)</c> and pushes it with <c>--url</c>, so the canvas draws a declared
/// slice's examples before any specification exists.
/// </summary>
public class SpecificationBodyMappingTests
{
    private static readonly JsonSerializerOptions Wire = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(namingPolicy: null) }
    };

    /// <summary>One of every act and outcome kind, with every slot the model has filled.</summary>
    private static ScenarioModel everything(ScenarioAct act) => new("everything")
    {
        Status = ScenarioStatus.Informational,
        Rule = "one subscription per student",
        Note = "the catalogue is already published",
        GivenEvents =
        [
            new GivenEvent("Course Defined", new Dictionary<string, string> { ["courseId"] = "c-1", ["capacity"] = "10" })
                { Stream = "Course", Tags = new Dictionary<string, string> { ["courseId"] = "c-1" } },
            new GivenEvent("Student Registered", new Dictionary<string, string> { ["studentId"] = "s-1" }),
        ],
        Context =
        [
            new ContextReadModel("Course Capacity", new Dictionary<string, string> { ["seats"] = "9" }),
            new ContextReadModel("Roster", ScenarioModel.None) { Rows = [new Dictionary<string, string> { ["studentId"] = "s-2" }] },
        ],
        Clock = "2026-11-28T12:00Z",
        Tenant = "acme",
        Actor = "Student",
        Act = act,
        Outcomes =
        [
            new EventEmitted("Student Subscribed", new Dictionary<string, string> { ["studentId"] = "s-1" })
                { Stream = "Course", Tags = new Dictionary<string, string> { ["courseId"] = "c-1" }, IgnoredMembers = ["subscribedAt"] },
            new ReadModelOutcome("Roster", ReadModelShape.Rows, MatchMode.Exact, ScenarioModel.None)
                { Rows = [new Dictionary<string, string> { ["studentId"] = "s-1" }, new Dictionary<string, string> { ["studentId"] = "s-2" }], Id = "c-1" },
            new ReadModelOutcome("Course Capacity", ReadModelShape.Partial, MatchMode.Subset, new Dictionary<string, string> { ["seats"] = "8" }),
            new Refusal("Course is full", RefusalKind.ProblemDetails, ["c-1"]),
            new MessageCaused("Send Welcome", new Dictionary<string, string> { ["studentId"] = "s-1" }, Scheduled: true),
            new BoundaryExpectation("course c-1", ["Student Subscribed"], ["Course Renamed"]),
            new NothingEmitted(),
        ],
    };

    private static readonly ScenarioAct[] acts =
    [
        new MessageReceived("Subscribe Student", new Dictionary<string, string> { ["courseId"] = "c-1" }),
        new MessagePublished("Subscribe Student", new Dictionary<string, string> { ["courseId"] = "c-1" }),
        new HttpRequest("POST", "/courses/{courseId}/students", "Subscribe Student", new Dictionary<string, string> { ["studentId"] = "s-1" })
            { RouteValues = new Dictionary<string, string> { ["courseId"] = "c-1" } },
        new ReadModelQueried("Roster", new Dictionary<string, string> { ["courseId"] = "c-1" }),
        new TimeAdvances("2 days"),
        new ForeignEventReceived("Payment Settled", new Dictionary<string, string> { ["amount"] = "25" }),
        new ScheduledMessagesExecute(),
    ];

    public static TheoryData<ScenarioAct> Acts => new(acts);

    // ---------------------------------------------------------------- the kind table

    [Fact]
    public void every_act_kind_maps_to_the_jasperfx_kind_of_the_same_name_with_its_subject_and_values()
    {
        var bodies = acts.Select(x => (Act: x, Body: SpecificationBodies.ToBody(new ScenarioModel("x") { Act = x }))).ToList();

        bodies.Select(x => x.Body.Act!.Kind).ShouldBe(
        [
            SpecificationActKind.MessageReceived, SpecificationActKind.MessagePublished, SpecificationActKind.HttpRequest,
            SpecificationActKind.ReadModelQueried, SpecificationActKind.TimeAdvances, SpecificationActKind.ForeignEventReceived,
            SpecificationActKind.ScheduledMessagesExecute
        ]);

        // Subject stands in for Message / Body / ReadModel / Event; Values for Values / Parameters
        bodies[0].Body.Act!.ShouldSatisfyAllConditions(x => x.Subject.ShouldBe("Subscribe Student"), x => x.Values["courseId"].ShouldBe("c-1"));
        bodies[2].Body.Act!.ShouldSatisfyAllConditions(
            x => x.Method.ShouldBe("POST"),
            x => x.Route.ShouldBe("/courses/{courseId}/students"),
            x => x.Subject.ShouldBe("Subscribe Student"),
            x => x.Values["studentId"].ShouldBe("s-1"),
            x => x.RouteValues["courseId"].ShouldBe("c-1"));
        bodies[3].Body.Act!.ShouldSatisfyAllConditions(x => x.Subject.ShouldBe("Roster"), x => x.Values["courseId"].ShouldBe("c-1"));
        bodies[4].Body.Act!.By.ShouldBe("2 days");
        bodies[5].Body.Act!.Subject.ShouldBe("Payment Settled");
        bodies[6].Body.Act!.Subject.ShouldBeNull();
    }

    [Fact]
    public void every_outcome_kind_and_every_enum_maps_by_name()
    {
        var body = SpecificationBodies.ToBody(everything(new ScheduledMessagesExecute()));

        body.Status.ShouldBe(SpecificationStatus.Informational);
        body.Rule.ShouldBe("one subscription per student");
        body.Note.ShouldBe("the catalogue is already published");
        body.Clock.ShouldBe("2026-11-28T12:00Z");
        body.Tenant.ShouldBe("acme");
        body.Actor.ShouldBe("Student");

        body.GivenEvents[0].ShouldSatisfyAllConditions(
            x => x.Event.ShouldBe("Course Defined"),
            x => x.Values["capacity"].ShouldBe("10"),
            x => x.Stream.ShouldBe("Course"),
            x => x.Tags["courseId"].ShouldBe("c-1"));
        body.GivenEvents[1].Stream.ShouldBeNull();
        body.Context[0].Values["seats"].ShouldBe("9");
        body.Context[1].Rows!.Single()["studentId"].ShouldBe("s-2");

        body.Outcomes.Select(x => x.Kind).ShouldBe(
        [
            SpecificationOutcomeKind.EventEmitted, SpecificationOutcomeKind.ReadModel, SpecificationOutcomeKind.ReadModel,
            SpecificationOutcomeKind.Refusal, SpecificationOutcomeKind.MessageCaused, SpecificationOutcomeKind.BoundaryExpectation,
            SpecificationOutcomeKind.NothingEmitted
        ]);

        body.Outcomes[0].ShouldSatisfyAllConditions(
            x => x.Subject.ShouldBe("Student Subscribed"),
            x => x.Stream.ShouldBe("Course"),
            x => x.Tags["courseId"].ShouldBe("c-1"),
            x => x.IgnoredMembers.ShouldBe(["subscribedAt"]));
        body.Outcomes[1].ShouldSatisfyAllConditions(
            x => x.Shape.ShouldBe(SpecificationReadModelShape.Rows),
            x => x.Match.ShouldBe(SpecificationMatchMode.Exact),
            x => x.Rows.Count.ShouldBe(2),
            x => x.Id.ShouldBe("c-1"));
        body.Outcomes[2].ShouldSatisfyAllConditions(
            x => x.Shape.ShouldBe(SpecificationReadModelShape.Partial),
            x => x.Match.ShouldBe(SpecificationMatchMode.Subset),
            x => x.Values["seats"].ShouldBe("8"));
        body.Outcomes[3].ShouldSatisfyAllConditions(
            x => x.Reason.ShouldBe("Course is full"),
            x => x.RefusalKind.ShouldBe(SpecificationRefusalKind.ProblemDetails),
            x => x.Mentioned.ShouldBe(["c-1"]));
        body.Outcomes[4].ShouldSatisfyAllConditions(x => x.Subject.ShouldBe("Send Welcome"), x => x.Scheduled.ShouldBeTrue());
        body.Outcomes[5].ShouldSatisfyAllConditions(
            x => x.Query.ShouldBe("course c-1"),
            x => x.Conflicting.ShouldBe(["Student Subscribed"]),
            x => x.NotConflicting.ShouldBe(["Course Renamed"]));
        body.Refuses.ShouldBeTrue();
    }

    [Fact]
    public void the_slice_binding_is_not_on_the_body()
    {
        var model = new ScenarioModel("bound") { Slice = "SubscribeStudent", Chapter = "Enrolment", Pattern = "Command", SourceId = "spec-1" };

        var json = JsonSerializer.Serialize(SpecificationBodies.ToBody(model), Wire);
        json.ShouldNotContain("SubscribeStudent");
        json.ShouldNotContain("Enrolment");
        json.ShouldNotContain("spec-1");
    }

    [Theory]
    [MemberData(nameof(Acts))]
    public void a_body_round_trips_through_the_scenario_model_and_back(ScenarioAct act)
    {
        var body = SpecificationBodies.ToBody(everything(act));

        var again = SpecificationBodies.ToBody(SpecificationBodies.ToScenario("everything", body));

        JsonSerializer.Serialize(again, Wire).ShouldBe(JsonSerializer.Serialize(body, Wire));
    }

    [Fact]
    public void a_kind_this_bobcat_has_no_record_for_is_left_out_rather_than_guessed()
    {
        var body = new SpecificationBody
        {
            Act = new SpecificationActDescriptor((SpecificationActKind)99) { Subject = "Later" },
            Outcomes = [new SpecificationOutcomeDescriptor((SpecificationOutcomeKind)99), SpecificationOutcomeDescriptor.NothingEmitted()],
        };

        var scenario = SpecificationBodies.ToScenario("newer", body);

        scenario.Act.ShouldBeNull();
        scenario.Outcomes.ShouldHaveSingleItem().ShouldBeOfType<NothingEmitted>();
    }

    // ---------------------------------------------------------------- what the import writes and pushes

    private const string Board =
        """
        slices:
          Registration:
            steps:
              - c: Register User
              - e: User/User Registered
              - v: User Profile
            tests:
              EmailMustBeUnique:
                given:
                  - e: User/User Registered
                    props: { email: joe@example.com }
                  - v: User Profile
                    props: { email: joe@example.com }
                when:
                  - c: Register User
                    props: { email: joe@example.com, password: Str0ng }
                then:
                  - x: Email Already In Use
                    props: { email: joe@example.com }
              Registers:
                when:
                  - c: Register User
                    props: { email: alice@example.com }
                then:
                  - e: User/User Registered
                    props: { email: alice@example.com }
                  - v: User Profile
                    props: { email: alice@example.com }
              ProfileExists:
                then:
                  - v: User Profile
        """;

    private static ImportedEventModel imported() => EmlangImport.ToCurated(EmlangReader.Read(Board), "Users").Model;

    [Fact]
    public void the_import_links_each_example_with_its_body_and_the_compiled_definition_says_what_the_push_says()
    {
        var model = imported();
        var generated = CSharpModelWriter.Write(model);

        // Bodies carry values, so the definition needs the dictionary's namespace and must still compile clean
        generated.Definition.ShouldContain("using System.Collections.Generic;");
        generated.Definition.ShouldContain(".LinksToSpecification(\"RegisterUser/email must be unique\", new SpecificationBody");
        CSharpModelWriterTests.compile(generated).ShouldBeEmpty();

        var fromCode = CSharpModelWriterTests.build(generated);
        var fromModel = ImportedModelMapper.ToDescriptor(model);

        // The whole claim in one assertion: the generated C# says of every example what the --url push says
        bodies(fromCode).ShouldBe(bodies(fromModel));
        bodies(fromCode).Keys.ShouldBe(["RegisterUser/email must be unique", "RegisterUser/registers", "UserProfile/profile exists"], ignoreOrder: true);
    }

    [Fact]
    public void the_body_names_types_as_the_stubs_do_and_keeps_prose_and_values_as_the_board_wrote_them()
    {
        var descriptor = ImportedModelMapper.ToDescriptor(imported());

        var body = descriptor.Slices.Single(x => x.Name == "RegisterUser").Specifications
            .Single(x => x.Identity == "RegisterUser/email must be unique").Body.ShouldNotBeNull();

        body.GivenEvents.Single().Event.ShouldBe("UserRegistered");
        body.Context.Single().ReadModel.ShouldBe("UserProfile");
        body.Act!.Subject.ShouldBe("RegisterUser");
        body.Act.Values.ShouldBe(new Dictionary<string, string> { ["email"] = "joe@example.com", ["password"] = "Str0ng" });

        var refusal = body.Outcomes.Single();
        refusal.Kind.ShouldBe(SpecificationOutcomeKind.Refusal);
        refusal.Reason.ShouldBe("Email Already In Use");
        refusal.Mentioned.ShouldBe(["joe@example.com"]);

        // A view-only example has no act and the one read model
        var view = descriptor.Slices.Single(x => x.Name == "UserProfile").Specifications.Single().Body.ShouldNotBeNull();
        view.Act.ShouldBeNull();
        view.Outcomes.Single().Shape.ShouldBe(SpecificationReadModelShape.Single);
    }

    [Fact]
    public void a_blocked_slices_examples_are_pending_on_the_body()
    {
        // emlang has no slice status; the EM Spec export's reader sets it (bobcat#846), so it is set here as that reader does
        var blocked = new EmlangBoard(EmlangReader.Read(Board).Chapters.Select(x => x with { Status = "Blocked" }).ToList());
        var descriptor = ImportedModelMapper.ToDescriptor(EmlangImport.ToCurated(blocked, "Users").Model);

        descriptor.Slices.SelectMany(x => x.Specifications).Select(x => x.Body!.Status).Distinct()
            .ShouldBe([SpecificationStatus.Pending]);
    }

    [Fact]
    public void a_specified_body_replaces_the_imports_declared_one_on_merge()
    {
        // jasperfx#1300: the real specification's body arrives on the Specified rung through the manifest join, and
        // that rung wins the slice's whole Specifications list (#995): the spec's body replaces the board's for the
        // same identity, and an example the board had that no spec answers is a disagreement over the links
        var declared = ImportedModelMapper.ToDescriptor(imported());
        var specified = new SpecificationBindingDescriptor("RegisterUser/registers")
        {
            CommandType = declared.Slices.Single(x => x.Name == "RegisterUser").CommandType,
            Body = new SpecificationBody
            {
                Act = SpecificationActDescriptor.HttpRequest("POST", "/users", "RegisterUser", new Dictionary<string, string> { ["Email"] = "alice@example.com" }),
                Outcomes = [SpecificationOutcomeDescriptor.EventEmitted("UserRegistered")],
            },
        };

        var merged = EventModelSpecifications.Link(declared, [specified]);

        merged.Hotspots.ShouldBeEmpty("the binding resolved to its slice");
        var slice = merged.Slices.Single(x => x.Name == "RegisterUser");
        var specification = slice.Specifications.ShouldHaveSingleItem();
        specification.Identity.ShouldBe("RegisterUser/registers");
        specification.Body!.Act!.Kind.ShouldBe(SpecificationActKind.HttpRequest);
        specification.Body.Act.Values["Email"].ShouldBe("alice@example.com");

        // The board's unanswered example is the one thing reported, and it is about the LINKS, never about a body
        slice.Hotspots.ShouldHaveSingleItem().Text.ShouldContain("email must be unique");

        // A spec with no body of its own takes the board's, since a body is carried rather than disagreed about
        var bodiless = EventModelSpecifications.Link(declared, [specified with { Body = null }]);
        bodiless.Slices.Single(x => x.Name == "RegisterUser").Specifications.ShouldHaveSingleItem().Body!.Act!.Kind
            .ShouldBe(SpecificationActKind.MessageReceived);
    }

    private static IReadOnlyDictionary<string, string> bodies(EventModelDescriptor descriptor)
        => descriptor.Slices.SelectMany(x => x.Specifications)
            .ToDictionary(x => x.Identity, x => x.Body is null ? "" : JsonSerializer.Serialize(x.Body, Wire), StringComparer.Ordinal);
}
