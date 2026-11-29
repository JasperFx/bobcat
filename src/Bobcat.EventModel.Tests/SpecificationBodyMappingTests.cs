using System.Text.Json;
using Bobcat.EventModel.Emlang;
using Bobcat.EventModel.Scenarios;
using JasperFx.Events.EventModeling;
using Shouldly;

namespace Bobcat.EventModel.Tests;

/// <summary>
/// bobcat#862: <see cref="SpecificationBodies"/> is the one mapping from Bobcat's <see cref="ScenarioModel"/> to
/// JasperFx's <see cref="SpecificationBody"/>, member for member; the import writes it into
/// <c>LinksToSpecification(identity, body)</c> and pushes it with the model.
/// </summary>
public class SpecificationBodyMappingTests
{
    private static readonly Dictionary<string, string> Values = new() { ["Email"] = "joe@example.com", ["Count"] = "2" };

    [Fact]
    public void the_scalar_members_map_by_name_and_the_binding_stays_off_the_body()
    {
        var model = new ScenarioModel("registers")
        {
            Slice = "RegisterUser", Chapter = "Registration", Pattern = "Command", SourceId = "spec-1",
            Status = ScenarioStatus.Pending, Rule = "one account per email", Note = "from the kick-off",
            Clock = "2026-01-01T09:00:00Z", Tenant = "acme", Actor = "Member",
        };

        var body = SpecificationBodies.From(model);

        body.Status.ShouldBe(SpecificationStatus.Pending);
        body.Rule.ShouldBe("one account per email");
        body.Note.ShouldBe("from the kick-off");
        body.Clock.ShouldBe("2026-01-01T09:00:00Z");
        body.Tenant.ShouldBe("acme");
        body.Actor.ShouldBe("Member");
        body.Act.ShouldBeNull();
        body.GivenEvents.ShouldBeEmpty();
        body.Outcomes.ShouldBeEmpty();

        // The slice binding and the source id belong to the descriptor that carries the body
        var json = JsonSerializer.Serialize(body);
        json.ShouldNotContain("RegisterUser");
        json.ShouldNotContain("Registration");
        json.ShouldNotContain("spec-1");
    }

    [Fact]
    public void every_status_maps_by_name()
    {
        foreach (var status in Enum.GetValues<ScenarioStatus>())
            SpecificationBodies.From(new ScenarioModel("x") { Status = status }).Status.ToString().ShouldBe(status.ToString());
    }

    [Fact]
    public void givens_and_context_carry_values_streams_tags_and_rows()
    {
        var rows = new List<IReadOnlyDictionary<string, string>> { new Dictionary<string, string> { ["Id"] = "1" } };
        var model = new ScenarioModel("x")
        {
            GivenEvents =
            [
                new GivenEvent("UserRegistered", Values) { Stream = "User", Tags = new Dictionary<string, string> { ["email"] = "joe@example.com" } },
                new GivenEvent("UserRenamed", ScenarioModel.None),
            ],
            Context =
            [
                new ContextReadModel("UserProfile", Values),
                new ContextReadModel("UserList", ScenarioModel.None) { Rows = rows },
            ],
        };

        var body = SpecificationBodies.From(model);

        body.GivenEvents.Count.ShouldBe(2);
        body.GivenEvents[0].ShouldSatisfyAllConditions(
            x => x.Event.ShouldBe("UserRegistered"),
            x => x.Values.ShouldBe(Values),
            x => x.Stream.ShouldBe("User"),
            x => x.Tags["email"].ShouldBe("joe@example.com"));
        body.GivenEvents[1].ShouldSatisfyAllConditions(x => x.Stream.ShouldBeNull(), x => x.Values.ShouldBeEmpty(), x => x.Tags.ShouldBeEmpty());
        body.Context[0].ShouldSatisfyAllConditions(x => x.ReadModel.ShouldBe("UserProfile"), x => x.Values.ShouldBe(Values), x => x.Rows.ShouldBeNull());
        body.Context[1].Rows.ShouldBe(rows);
    }

    public static TheoryData<ScenarioAct, SpecificationActKind, string?> Acts => new()
    {
        { new MessageReceived("RegisterUser", Values), SpecificationActKind.MessageReceived, "RegisterUser" },
        { new MessagePublished("UserRegistered", Values), SpecificationActKind.MessagePublished, "UserRegistered" },
        { new HttpRequest("POST", "/users", "RegisterUser", Values), SpecificationActKind.HttpRequest, "RegisterUser" },
        { new HttpRequest("DELETE", "/users/{id}", null, ScenarioModel.None) { RouteValues = Values }, SpecificationActKind.HttpRequest, null },
        { new ReadModelQueried("UserList", Values), SpecificationActKind.ReadModelQueried, "UserList" },
        { new TimeAdvances("3 days"), SpecificationActKind.TimeAdvances, null },
        { new ForeignEventReceived("PaymentSettled", Values), SpecificationActKind.ForeignEventReceived, "PaymentSettled" },
        { new ScheduledMessagesExecute(), SpecificationActKind.ScheduledMessagesExecute, null },
    };

    [Theory]
    [MemberData(nameof(Acts))]
    public void every_act_kind_maps_to_its_factory(ScenarioAct act, SpecificationActKind kind, string? subject)
    {
        var mapped = SpecificationBodies.Act(act);

        mapped.Kind.ShouldBe(kind);
        mapped.Subject.ShouldBe(subject);

        switch (act)
        {
            case MessageReceived or MessagePublished or ForeignEventReceived or ReadModelQueried:
                mapped.Values.ShouldBe(Values);
                break;
            case HttpRequest http:
                mapped.Method.ShouldBe(http.Method);
                mapped.Route.ShouldBe(http.Route);
                mapped.Values.ShouldBe(http.Values);
                mapped.RouteValues.ShouldBe(http.RouteValues);
                break;
            case TimeAdvances:
                mapped.By.ShouldBe("3 days");
                break;
        }
    }

    public static TheoryData<ScenarioOutcome, SpecificationOutcomeKind> Outcomes => new()
    {
        { new EventEmitted("UserRegistered", Values) { Stream = "User", Tags = new Dictionary<string, string> { ["email"] = "e" }, IgnoredMembers = ["RegisteredAt"] }, SpecificationOutcomeKind.EventEmitted },
        { new ReadModelOutcome("UserList", ReadModelShape.Rows, MatchMode.Exact, ScenarioModel.None) { Rows = [Values], Id = "list-1" }, SpecificationOutcomeKind.ReadModel },
        { new Refusal("Email already in use", RefusalKind.Validation, ["joe@example.com"]), SpecificationOutcomeKind.Refusal },
        { new MessageCaused("SendWelcome", Values, Scheduled: true), SpecificationOutcomeKind.MessageCaused },
        { new BoundaryExpectation("course c-1", ["StudentEnrolled"], ["CourseRenamed"]), SpecificationOutcomeKind.BoundaryExpectation },
        { new NothingEmitted(), SpecificationOutcomeKind.NothingEmitted },
    };

    [Theory]
    [MemberData(nameof(Outcomes))]
    public void every_outcome_kind_maps_to_its_factory(ScenarioOutcome outcome, SpecificationOutcomeKind kind)
    {
        var mapped = SpecificationBodies.Outcome(outcome);

        mapped.Kind.ShouldBe(kind);
        switch (outcome)
        {
            case EventEmitted e:
                mapped.Subject.ShouldBe("UserRegistered");
                mapped.Values.ShouldBe(Values);
                mapped.Stream.ShouldBe("User");
                mapped.Tags.ShouldBe(e.Tags);
                mapped.IgnoredMembers.ShouldBe(["RegisteredAt"]);
                break;
            case ReadModelOutcome:
                mapped.Subject.ShouldBe("UserList");
                mapped.Shape.ShouldBe(SpecificationReadModelShape.Rows);
                mapped.Match.ShouldBe(SpecificationMatchMode.Exact);
                mapped.Rows.Single().ShouldBe(Values);
                mapped.Id.ShouldBe("list-1");
                break;
            case Refusal:
                mapped.Reason.ShouldBe("Email already in use");
                mapped.RefusalKind.ShouldBe(SpecificationRefusalKind.Validation);
                mapped.Mentioned.ShouldBe(["joe@example.com"]);
                break;
            case MessageCaused:
                mapped.Subject.ShouldBe("SendWelcome");
                mapped.Values.ShouldBe(Values);
                mapped.Scheduled.ShouldBeTrue();
                break;
            case BoundaryExpectation:
                mapped.Query.ShouldBe("course c-1");
                mapped.Conflicting.ShouldBe(["StudentEnrolled"]);
                mapped.NotConflicting.ShouldBe(["CourseRenamed"]);
                break;
        }
    }

    [Fact]
    public void the_three_enums_map_member_for_member()
    {
        foreach (var shape in Enum.GetValues<ReadModelShape>())
        foreach (var match in Enum.GetValues<MatchMode>())
        {
            var mapped = SpecificationBodies.Outcome(new ReadModelOutcome("R", shape, match, ScenarioModel.None));
            mapped.Shape.ToString().ShouldBe(shape.ToString());
            mapped.Match.ToString().ShouldBe(match.ToString());
        }

        foreach (var kind in Enum.GetValues<RefusalKind>())
            SpecificationBodies.Outcome(new Refusal("r", kind, [])).RefusalKind.ToString().ShouldBe(kind.ToString());
    }

    [Fact]
    public void the_names_function_renames_types_and_nothing_else()
    {
        var model = new ScenarioModel("x")
        {
            GivenEvents = [new GivenEvent("User Registered", Values) { Stream = "User Account" }],
            Context = [new ContextReadModel("User Profile", ScenarioModel.None)],
            Act = new HttpRequest("POST", "/users", "Register User", Values),
            Outcomes =
            [
                new EventEmitted("User Renamed", ScenarioModel.None) { Stream = "User Account" },
                new MessageCaused("Send Welcome", ScenarioModel.None, false),
                new Refusal("Email Already In Use", RefusalKind.Refused, ["joe@example.com"]),
            ],
        };

        var body = SpecificationBodies.From(model, x => x.Replace(" ", ""));

        body.GivenEvents.Single().ShouldSatisfyAllConditions(x => x.Event.ShouldBe("UserRegistered"), x => x.Stream.ShouldBe("UserAccount"), x => x.Values.ShouldBe(Values));
        body.Context.Single().ReadModel.ShouldBe("UserProfile");
        body.Act!.ShouldSatisfyAllConditions(x => x.Subject.ShouldBe("RegisterUser"), x => x.Route.ShouldBe("/users"), x => x.Values.ShouldBe(Values));
        body.Outcomes[0].ShouldSatisfyAllConditions(x => x.Subject.ShouldBe("UserRenamed"), x => x.Stream.ShouldBe("UserAccount"));
        body.Outcomes[1].Subject.ShouldBe("SendWelcome");
        // A refusal's reason and what it mentions are prose and values, never type names
        body.Outcomes[2].ShouldSatisfyAllConditions(x => x.Reason.ShouldBe("Email Already In Use"), x => x.Mentioned.ShouldBe(["joe@example.com"]));
    }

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
        """;

    [Fact]
    public void a_reader_lowered_emlang_example_maps_to_the_body_it_states()
    {
        var test = EmlangReader.Read(Board).Chapters.Single().Tests.Single(x => x.Name == "EmailMustBeUnique");

        var body = SpecificationBodies.From(test.Model);

        body.Status.ShouldBe(SpecificationStatus.Normal);
        body.GivenEvents.Single().ShouldSatisfyAllConditions(
            x => x.Event.ShouldBe("User Registered"),
            x => x.Values["email"].ShouldBe("joe@example.com"),
            x => x.Stream.ShouldBeNull());
        body.Context.Single().ShouldSatisfyAllConditions(
            x => x.ReadModel.ShouldBe("User Profile"),
            x => x.Values["email"].ShouldBe("joe@example.com"));
        body.Act!.ShouldSatisfyAllConditions(
            x => x.Kind.ShouldBe(SpecificationActKind.MessageReceived),
            x => x.Subject.ShouldBe("Register User"),
            x => x.Values["password"].ShouldBe("Str0ng"));
        body.Outcomes.Single().ShouldSatisfyAllConditions(
            x => x.Kind.ShouldBe(SpecificationOutcomeKind.Refusal),
            x => x.Reason.ShouldBe("Email Already In Use"),
            x => x.RefusalKind.ShouldBe(SpecificationRefusalKind.Refused),
            x => x.Mentioned.ShouldBe(["joe@example.com"]));
        body.Refuses.ShouldBeTrue();
    }

    // ---- the import half: what the definition's LinksToSpecification(identity, body) says ----

    private static ImportedEventModel imported() => EmlangImport.ToCurated(EmlangReader.Read(Board), "Users").Model;

    [Fact]
    public void the_import_writes_each_example_as_a_body_on_its_link_named_as_the_stubs_are()
    {
        var generated = CSharpModelWriter.Write(imported());

        generated.Definition.ShouldContain(".LinksToSpecification(\"RegisterUser/Registers\", new SpecificationBody");
        generated.Definition.ShouldContain("Act = SpecificationActDescriptor.MessageReceived(\"RegisterUser\", new Dictionary<string, string> { [\"email\"] = \"alice@example.com\" }),");
        generated.Definition.ShouldContain("SpecificationOutcomeDescriptor.EventEmitted(\"UserRegistered\", new Dictionary<string, string> { [\"email\"] = \"alice@example.com\" }),");
        generated.Definition.ShouldContain("SpecificationOutcomeDescriptor.ReadModel(\"UserProfile\", SpecificationReadModelShape.Partial, SpecificationMatchMode.Subset, new Dictionary<string, string> { [\"email\"] = \"alice@example.com\" }),");
        generated.Definition.ShouldContain("GivenEvents = [new GivenEventDescriptor(\"UserRegistered\") { Values = new Dictionary<string, string> { [\"email\"] = \"joe@example.com\" } }],");
        generated.Definition.ShouldContain("Context = [new ContextReadModelDescriptor(\"UserProfile\") { Values = new Dictionary<string, string> { [\"email\"] = \"joe@example.com\" } }],");
        generated.Definition.ShouldContain("Outcomes = [SpecificationOutcomeDescriptor.Refusal(\"Email Already In Use\", SpecificationRefusalKind.Refused, [\"joe@example.com\"])],");
        generated.Definition.ShouldContain("using System.Collections.Generic;");

        CSharpModelWriterTests.compile(generated).ShouldBeEmpty();
    }

    [Fact]
    public void the_written_bodies_mean_what_the_pushed_model_says()
    {
        var model = imported();
        var fromCode = CSharpModelWriterTests.build(CSharpModelWriter.Write(model));
        var fromModel = ImportedModelMapper.ToDescriptor(model);

        string bodies(EventModelDescriptor descriptor) => JsonSerializer.Serialize(descriptor.Slices
            .SelectMany(s => s.Specifications)
            .OrderBy(s => s.Identity, StringComparer.Ordinal)
            .Select(s => new { s.Identity, s.Body })
            .ToList());

        bodies(fromModel).ShouldContain("\"Identity\":\"RegisterUser/email must be unique\"");
        bodies(fromModel).ShouldContain("\"Subject\":\"RegisterUser\"");
        bodies(fromCode).ShouldBe(bodies(fromModel));
    }

    [Fact]
    public void a_scenario_no_board_gave_links_by_identity_alone()
    {
        var model = imported();
        model.Slices.Single(x => x.Name == "RegisterUser").Specifications!.Scenarios.Add(new CuratedScenario { Name = "written by hand" });

        var generated = CSharpModelWriter.Write(model);

        generated.Definition.ShouldContain(".LinksToSpecification(\"RegisterUser/written by hand\")");
        CSharpModelWriterTests.compile(generated).ShouldBeEmpty();
    }
}
