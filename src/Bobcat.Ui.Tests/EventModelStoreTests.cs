using System.Text.Json;
using Bobcat.Supervisor.Tests;
using Bobcat.Ui.EventModel;
using Microsoft.AspNetCore.Http.HttpResults;
using Shouldly;

namespace Bobcat.Ui.Tests;

/// <summary>
/// Issue #108, the descriptor wire: PUT /api/event-model validates and stores the current
/// descriptor (latest wins, normalized to the shape the shared renderer types), GET reads it
/// back, and the document survives a restart beside the run archives.
/// </summary>
public class EventModelStoreTests : IDisposable
{
    private readonly string _dataPath = Path.Combine(Path.GetTempPath(), $"bobcat-event-model-{Guid.NewGuid():N}");

    public void Dispose()
    {
        try { Directory.Delete(_dataPath, recursive: true); } catch { }
    }

    private const string wallets =
        """
        {
          "name": "Wallets",
          "slices": [
            {
              "name": "CreditWallet",
              "domain": "Wallets",
              "pattern": "Command",
              "commandType": { "name": "CreditWallet", "fullName": "Wallets.CreditWallet", "assemblyName": "Wallets" },
              "emittedEvents": [{ "name": "WalletCredited", "fullName": "Wallets.WalletCredited", "assemblyName": "Wallets" }],
              "projectionTypes": [],
              "readModelTypes": [],
              "specifications": [{ "identity": "Wallet/Crediting a wallet", "resolvedTypes": [] }]
            }
          ]
        }
        """;

    [Fact]
    public void an_empty_store_reads_null_and_the_endpoint_404s()
    {
        var store = new EventModelStore(_dataPath);
        store.Read().ShouldBeNull();
        EventModelEndpoints.Get(store).ShouldBeOfType<NotFound>();
    }

    [Fact]
    public void a_descriptor_round_trips_normalized_with_the_computed_elements_on_it()
    {
        var store = new EventModelStore(_dataPath);
        store.TryStore(wallets).ShouldBeNull();

        var stored = JsonDocument.Parse(store.Read()!).RootElement;
        stored.GetProperty("name").GetString().ShouldBe("Wallets");

        var slice = stored.GetProperty("slices")[0];
        // Enum values stay PascalCase — the casing the shared renderer's TS mirror types.
        slice.GetProperty("pattern").GetString().ShouldBe("Command");
        // The typed round trip regenerates Elements/Edges — the rendering contract the SPA
        // draws from — so a producer that omitted them still yields a drawable document.
        slice.GetProperty("elements").EnumerateArray()
            .Select(e => e.GetProperty("kind").GetString())
            .ShouldBe(["Command", "Event"]);
        slice.GetProperty("edges").GetArrayLength().ShouldBe(1);
    }

    [Fact]
    public void camelCase_enum_values_from_another_producer_are_normalized_not_rejected()
    {
        var store = new EventModelStore(_dataPath);
        store.TryStore(wallets.Replace("\"Command\"", "\"command\"")).ShouldBeNull();

        JsonDocument.Parse(store.Read()!).RootElement
            .GetProperty("slices")[0].GetProperty("pattern").GetString().ShouldBe("Command");
    }

    // Wolverine 6.50's shape for a read-only GET (jasperfx#1003): a Query slice naming what it reads.
    private const string walletReads =
        """
        {
          "name": "Wallets",
          "slices": [
            {
              "name": "GetWallet",
              "domain": "Wallets",
              "pattern": "Query",
              "triggerKind": "Http",
              "triggerLabel": "GET /wallets/{id}",
              "readsFrom": [{ "name": "WalletView", "fullName": "Wallets.WalletView", "assemblyName": "Wallets" }],
              "specifications": []
            }
          ]
        }
        """;

    [Fact]
    public void a_query_slice_is_stored_as_a_query_rather_than_refused_or_folded_into_a_view()
    {
        var store = new EventModelStore(_dataPath);
        store.TryStore(walletReads).ShouldBeNull();

        var slice = JsonDocument.Parse(store.Read()!).RootElement.GetProperty("slices")[0];
        slice.GetProperty("pattern").GetString().ShouldBe("Query");
        slice.GetProperty("readsFrom")[0].GetProperty("name").GetString().ShouldBe("WalletView");
        slice.GetProperty("patternViolations").GetArrayLength().ShouldBe(0);
    }

    [Fact]
    public void the_wire_ordinal_4_reads_as_query()
    {
        var store = new EventModelStore(_dataPath);
        store.TryStore(walletReads.Replace("\"pattern\": \"Query\"", "\"pattern\": 4")).ShouldBeNull();

        JsonDocument.Parse(store.Read()!).RootElement
            .GetProperty("slices")[0].GetProperty("pattern").GetString().ShouldBe("Query");
    }

    [Fact]
    public void a_query_that_emits_events_carries_its_pattern_violation_to_the_viewer()
    {
        var store = new EventModelStore(_dataPath);
        var writing = walletReads.Replace("\"specifications\": []",
            "\"emittedEvents\": [{ \"name\": \"WalletRead\", \"fullName\": \"Wallets.WalletRead\", \"assemblyName\": \"Wallets\" }], \"specifications\": []");
        store.TryStore(writing).ShouldBeNull();

        var violation = JsonDocument.Parse(store.Read()!).RootElement
            .GetProperty("slices")[0].GetProperty("patternViolations")[0];
        violation.GetProperty("origin").GetString().ShouldBe("PatternViolation");
        violation.GetProperty("role").GetString().ShouldBe("EmittedEvents");
    }

    [Fact]
    public void a_pattern_this_build_does_not_name_reads_as_underived_instead_of_refusing_the_model()
    {
        // The next pattern JasperFx appends must not 400 every push from a newer producer.
        var store = new EventModelStore(_dataPath);
        store.TryStore(walletReads.Replace("\"Query\"", "\"Saga\"")).ShouldBeNull();

        var slice = JsonDocument.Parse(store.Read()!).RootElement.GetProperty("slices")[0];
        slice.GetProperty("name").GetString().ShouldBe("GetWallet");
        slice.GetProperty("pattern").ValueKind.ShouldBe(JsonValueKind.Null);

        // And an ordinal past the end is kept as given, not thrown on.
        store.TryStore(walletReads.Replace("\"pattern\": \"Query\"", "\"pattern\": 17")).ShouldBeNull();
        JsonDocument.Parse(store.Read()!).RootElement
            .GetProperty("slices")[0].GetProperty("pattern").GetInt32().ShouldBe(17);
    }

    [Fact]
    public void garbage_is_rejected_with_the_reason_and_the_stored_document_stands()
    {
        var store = new EventModelStore(_dataPath);
        store.TryStore(wallets).ShouldBeNull();

        store.TryStore("not json at all").ShouldNotBeNull();
        store.TryStore("{}").ShouldBe("the descriptor has no name");

        JsonDocument.Parse(store.Read()!).RootElement.GetProperty("name").GetString().ShouldBe("Wallets");
    }

    [Fact]
    public void the_document_survives_a_restart()
    {
        new EventModelStore(_dataPath).TryStore(wallets).ShouldBeNull();

        var restarted = new EventModelStore(_dataPath);
        JsonDocument.Parse(restarted.Read()!).RootElement.GetProperty("name").GetString().ShouldBe("Wallets");
    }

    [Fact]
    public void latest_push_wins_wholesale()
    {
        var store = new EventModelStore(_dataPath);
        store.TryStore(wallets).ShouldBeNull();
        store.TryStore("""{ "name": "Orders", "slices": [] }""").ShouldBeNull();

        var stored = JsonDocument.Parse(store.Read()!).RootElement;
        stored.GetProperty("name").GetString().ShouldBe("Orders");
        stored.GetProperty("slices").GetArrayLength().ShouldBe(0);
    }
    // Issue #169 — the change broadcast names the model it is about, so a console watching more
    // than one producer can say WHICH one moved rather than just "something changed".
    [Fact]
    public void the_stored_name_is_available_for_the_change_broadcast()
    {
        var store = new EventModelStore(_dataPath);
        store.Name.ShouldBeNull("nothing has been published yet");

        store.TryStore(wallets).ShouldBeNull();
        store.Name.ShouldBe("Wallets");

        store.TryStore("""{ "name": "Orders", "slices": [] }""").ShouldBeNull();
        store.Name.ShouldBe("Orders", "latest wins, for the name as much as for the document");
    }

    [Fact]
    public void a_rejected_push_leaves_the_name_alone()
    {
        // The broadcast only fires on success, but the name must not move either — a 400 has not
        // changed what the page would load.
        var store = new EventModelStore(_dataPath);
        store.TryStore(wallets).ShouldBeNull();

        store.TryStore("not json at all").ShouldNotBeNull();

        store.Name.ShouldBe("Wallets");
    }

    [Fact]
    public void the_name_survives_a_restart()
    {
        // Recovered from disk on construction, so the first broadcast after a console restart is
        // not anonymous.
        new EventModelStore(_dataPath).TryStore(wallets).ShouldBeNull();

        new EventModelStore(_dataPath).Name.ShouldBe("Wallets");
    }

    [Fact]
    public void a_corrupt_document_on_disk_does_not_stop_the_console_booting()
    {
        // Best-effort by design: a bad file on disk must not turn into a crash on the way up.
        Directory.CreateDirectory(_dataPath);
        File.WriteAllText(Path.Combine(_dataPath, "event-model.json"), "{ this is not json");

        var store = new EventModelStore(_dataPath);

        store.Name.ShouldBeNull();

        // ⚠️ This used to assert Read() handed the corrupt bytes back UNTOUCHED. It cannot any
        // more, and that is a consequence rather than a regression: Read() merges the sources
        // (CritterWatch#1212), and merging means parsing, so a document that does not parse cannot
        // participate. The stated intent of this test — the console still boots — is unchanged.
        store.Read().ShouldBeNull();
    }

    /// <summary>
    /// The other half of the same change: one corrupt source must not take the parseable ones with
    /// it. This is what the merge buys that verbatim passthrough could not.
    /// </summary>
    [Fact]
    public void a_corrupt_source_does_not_suppress_the_ones_that_parse()
    {
        Directory.CreateDirectory(_dataPath);
        new EventModelStore(_dataPath).TryStore(wallets).ShouldBeNull();
        File.WriteAllText(Path.Combine(_dataPath, "event-model.rubbish.json"), "{ this is not json");

        var store = new EventModelStore(_dataPath);

        store.Name.ShouldBe("Wallets");
        store.Read().ShouldNotBeNull();
    }


    // ---- bobcat#652: a runner's registration drops identities its suite no longer has -----------

    private const string probe =
        """
        {
          "name": "Bank",
          "slices": [
            {
              "name": "FreezeAccount",
              "specifications": [
                { "identity": "Watch Probe/freezing twice is still frozen", "resolvedTypes": [] },
                { "identity": "Watch Probe/freezing is frozen", "resolvedTypes": [] },
                { "identity": "Watch Probe/a row", "resolvedTypes": [] }
              ]
            },
            {
              "name": "OpenAccount",
              "specifications": [{ "identity": "Accounts/opens", "resolvedTypes": [] }]
            }
          ]
        }
        """;

    [Fact]
    public void a_registration_drops_the_identities_its_suite_no_longer_has_from_its_spec_half()
    {
        var store = new EventModelStore(_dataPath);
        store.TryStore(probe, EventModelStore.SpecSourceFor("BankAccountES.Tests")).ShouldBeNull();

        store.PruneSpecifications("BankAccountES.Tests",
            new HashSet<string> { "Watch Probe/freezing is frozen", "Watch Probe/a row (amount: 5)", "Accounts/opens" })
            .ShouldBe(["Bank"]);

        var slices = JsonDocument.Parse(store.Read()!).RootElement.GetProperty("slices");
        string[] identities(int slice) =>
            slices[slice].GetProperty("specifications").EnumerateArray().Select(x => x.GetProperty("identity").GetString()!).ToArray();

        // A data row keeps its method's identity bound
        identities(0).ShouldBe(["Watch Probe/freezing is frozen", "Watch Probe/a row"]);
        identities(1).ShouldBe(["Accounts/opens"]);

        // Persisted, and a second registration of the same list changes nothing
        new EventModelStore(_dataPath).PruneSpecifications("BankAccountES.Tests",
            new HashSet<string> { "Watch Probe/freezing is frozen", "Watch Probe/a row (amount: 5)", "Accounts/opens" })
            .ShouldBeEmpty();
    }

    [Fact]
    public void a_suite_that_published_no_spec_half_is_left_alone()
    {
        var store = new EventModelStore(_dataPath);
        store.TryStore(probe).ShouldBeNull();

        store.PruneSpecifications("BankAccountES.Tests", new HashSet<string>()).ShouldBeEmpty();
        store.Read()!.ShouldContain("freezing twice");
    }

    // ---- bobcat#859: the round-two descriptor members survive the store and the merge ---------------

    /// <summary>
    /// A dcb.events-shaped half (jasperfx#1297), with the structure (jasperfx#1298) and fields (jasperfx#1299)
    /// members beside it: what Bobcat 1.2.0's importer pushes for a Playground model or a typed EM Spec board.
    /// </summary>
    private const string courses =
        """
        {
          "name": "Courses",
          "tags": [
            { "name": "courseId", "innerType": { "name": "String", "fullName": "System.String", "assemblyName": "System.Private.CoreLib" } },
            { "name": "studentId", "innerType": { "name": "String", "fullName": "System.String", "assemblyName": "System.Private.CoreLib" } }
          ],
          "shapes": [
            {
              "type": { "name": "SubscribeStudent", "fullName": "Courses.SubscribeStudent", "assemblyName": "Courses" },
              "fields": [
                { "name": "CourseId", "type": { "name": "String", "fullName": "System.String", "assemblyName": "System.Private.CoreLib" }, "tag": "courseId" },
                { "name": "StudentEmail", "type": { "name": "String", "fullName": "System.String", "assemblyName": "System.Private.CoreLib" }, "pii": true,
                  "mapping": { "source": { "name": "StudentRegistered", "fullName": "Courses.StudentRegistered", "assemblyName": "Courses" }, "field": "Email" } }
              ]
            }
          ],
          "slices": [
            {
              "name": "SubscribeStudent",
              "pattern": "Command",
              "description": "A student takes a seat on a course.",
              "screen": "Course catalogue",
              "actor": { "name": "Student", "requiredRoles": ["student"] },
              "commandType": { "name": "SubscribeStudent", "fullName": "Courses.SubscribeStudent", "assemblyName": "Courses" },
              "emittedEvents": [{ "name": "StudentSubscribed", "fullName": "Courses.StudentSubscribed", "assemblyName": "Courses" }],
              "eventTags": [{ "event": { "name": "StudentSubscribed", "fullName": "Courses.StudentSubscribed", "assemblyName": "Courses" }, "tags": ["courseId", "studentId"] }],
              "reads": [{ "kind": "Projection", "type": { "name": "CourseCapacity", "fullName": "Courses.CourseCapacity", "assemblyName": "Courses" }, "tag": "courseId", "member": "CourseId" }],
              "untaggedProjections": [{ "name": "TotalCourses", "fullName": "Courses.TotalCourses", "assemblyName": "Courses" }],
              "rejectionReasons": ["Course is full", "Student is already subscribed"],
              "elementDescriptions": [{ "type": { "name": "StudentSubscribed", "fullName": "Courses.StudentSubscribed", "assemblyName": "Courses" }, "text": "The seat is taken." }],
              "specifications": []
            },
            {
              "name": "RemindStudents",
              "pattern": "Automation",
              "triggerKind": "JobScheduler",
              "schedule": { "kind": "Cron", "cron": "0 9 * * MON" },
              "commandType": { "name": "RemindStudents", "fullName": "Courses.RemindStudents", "assemblyName": "Courses" },
              "specifications": []
            }
          ]
        }
        """;

    [Fact]
    public void the_dcb_structure_and_field_members_round_trip_through_the_store()
    {
        var store = new EventModelStore(_dataPath);
        store.TryStore(courses).ShouldBeNull();

        var stored = JsonDocument.Parse(store.Read()!).RootElement;

        // Model level: the tag catalogue and the type shapes (jasperfx#1297, #1299).
        stored.GetProperty("tags").EnumerateArray().Select(t => t.GetProperty("name").GetString()).ShouldBe(["courseId", "studentId"]);
        var fields = stored.GetProperty("shapes")[0].GetProperty("fields");
        fields[0].GetProperty("tag").GetString().ShouldBe("courseId");
        fields[1].GetProperty("pii").GetBoolean().ShouldBeTrue();
        fields[1].GetProperty("mapping").GetProperty("field").GetString().ShouldBe("Email");

        var subscribe = stored.GetProperty("slices")[0];
        subscribe.GetProperty("eventTags")[0].GetProperty("tags").EnumerateArray().Select(x => x.GetString()).ShouldBe(["courseId", "studentId"]);
        subscribe.GetProperty("reads")[0].GetProperty("kind").GetString().ShouldBe("Projection");
        subscribe.GetProperty("reads")[0].GetProperty("member").GetString().ShouldBe("CourseId");
        subscribe.GetProperty("untaggedProjections")[0].GetProperty("name").GetString().ShouldBe("TotalCourses");
        subscribe.GetProperty("rejectionReasons").EnumerateArray().Select(x => x.GetString()).ShouldBe(["Course is full", "Student is already subscribed"]);
        // The boundary is computed on read from the reads, so the stored copy carries it for the canvas.
        subscribe.GetProperty("boundaryQuery").GetProperty("terms")[0].GetProperty("tag").GetString().ShouldBe("courseId");

        // Structure (jasperfx#1298): who, where, what it says.
        subscribe.GetProperty("actor").GetProperty("name").GetString().ShouldBe("Student");
        subscribe.GetProperty("actor").GetProperty("requiredRoles")[0].GetString().ShouldBe("student");
        subscribe.GetProperty("screen").GetString().ShouldBe("Course catalogue");
        subscribe.GetProperty("description").GetString().ShouldBe("A student takes a seat on a course.");
        subscribe.GetProperty("elementDescriptions")[0].GetProperty("text").GetString().ShouldBe("The seat is taken.");
        // The screen is also a card in the wireframe lane, and the enum stays PascalCase for the renderer.
        subscribe.GetProperty("elements").EnumerateArray().Select(e => e.GetProperty("kind").GetString()).ShouldContain("Screen");

        var remind = stored.GetProperty("slices")[1];
        remind.GetProperty("schedule").GetProperty("kind").GetString().ShouldBe("Cron");
        remind.GetProperty("schedule").GetProperty("cron").GetString().ShouldBe("0 9 * * MON");

        // And across a restart, from the file.
        var reloaded = JsonDocument.Parse(new EventModelStore(_dataPath).Read()!).RootElement.GetProperty("slices")[0];
        reloaded.GetProperty("rejectionReasons").GetArrayLength().ShouldBe(2);
        reloaded.GetProperty("reads").GetArrayLength().ShouldBe(1);
    }

    [Fact]
    public void the_merge_of_two_sources_keeps_the_round_two_members_beside_the_specifications()
    {
        // The application's (or the import's) half carries the boundary; the spec half carries the specs and
        // the refusal a specification met that the declared list lacks (jasperfx#1297's UndeclaredRejection).
        const string specsHalf =
            """
            {
              "name": "Courses",
              "slices": [
                {
                  "name": "SubscribeStudent",
                  "specifications": [{ "identity": "Subscribing/a full course refuses", "resolvedTypes": [] }],
                  "hotspots": [{ "origin": "UndeclaredRejection", "text": "Course is archived", "specificationIdentity": "Subscribing/a full course refuses" }]
                }
              ]
            }
            """;

        var store = new EventModelStore(_dataPath);
        store.TryStore(courses).ShouldBeNull();
        store.TryStore(specsHalf, "specs").ShouldBeNull();

        var merged = JsonDocument.Parse(store.Read()!).RootElement;
        merged.GetProperty("tags").GetArrayLength().ShouldBe(2);
        merged.GetProperty("shapes").GetArrayLength().ShouldBe(1);

        var subscribe = merged.GetProperty("slices").EnumerateArray().Single(s => s.GetProperty("name").GetString() == "SubscribeStudent");
        subscribe.GetProperty("specifications")[0].GetProperty("identity").GetString().ShouldBe("Subscribing/a full course refuses");
        subscribe.GetProperty("reads").GetArrayLength().ShouldBe(1);
        subscribe.GetProperty("eventTags").GetArrayLength().ShouldBe(1);
        subscribe.GetProperty("rejectionReasons").GetArrayLength().ShouldBe(2);
        subscribe.GetProperty("actor").GetProperty("name").GetString().ShouldBe("Student");
        subscribe.GetProperty("screen").GetString().ShouldBe("Course catalogue");
        subscribe.GetProperty("hotspots").EnumerateArray()
            .Select(h => h.GetProperty("origin").GetString()).ShouldContain("UndeclaredRejection");

        merged.GetProperty("slices").EnumerateArray().Single(s => s.GetProperty("name").GetString() == "RemindStudents")
            .GetProperty("schedule").GetProperty("cron").GetString().ShouldBe("0 9 * * MON");
    }

    // ---- bobcat#575 / #870: rules, questions and inferred hints (JasperFx 3.19) survive the store and the merge --

    [Fact]
    public void rules_questions_and_inferred_hints_ride_the_merge_with_the_example_map_the_renderer_reads()
    {
        // The import's half: the slice declares two rules and a question, and its aggregate is a guess
        const string importHalf =
            """
            {
              "name": "Bank",
              "slices": [
                {
                  "name": "WithdrawFunds",
                  "pattern": "Command",
                  "aggregateTypes": [{ "name": "Account", "fullName": "Bank.Account", "assemblyName": "" }],
                  "rules": [{ "text": "Cannot withdraw more than the balance" }, { "text": "A frozen account refuses every withdrawal" }],
                  "hotspots": [{ "origin": "Prose", "text": "Does a pending deposit count?", "isQuestion": true }],
                  "inferredHints": [{ "role": "AggregateTypes", "value": "Account", "type": { "name": "Account", "fullName": "Bank.Account", "assemblyName": "" } }]
                }
              ]
            }
            """;

        // The spec half: one specification claiming the first rule, as the generated source states it
        const string specsHalf =
            """
            {
              "name": "Bank",
              "slices": [
                {
                  "name": "WithdrawFunds",
                  "specifications": [{ "identity": "Withdrawing/an overdraft is refused", "resolvedTypes": [], "rule": "Cannot withdraw more than the balance" }]
                }
              ]
            }
            """;

        var store = new EventModelStore(_dataPath);
        store.TryStore(importHalf, "import").ShouldBeNull();
        store.TryStore(specsHalf, "specs").ShouldBeNull();

        var slice = JsonDocument.Parse(store.Read()!).RootElement.GetProperty("slices")[0];
        slice.GetProperty("rules").GetArrayLength().ShouldBe(2);
        slice.GetProperty("specifications")[0].GetProperty("rule").GetString().ShouldBe("Cannot withdraw more than the balance");

        var map = slice.GetProperty("exampleMap");
        var claimed = map.GetProperty("rules").EnumerateArray().Single(x => x.GetProperty("text").GetString() == "Cannot withdraw more than the balance");
        claimed.GetProperty("specifications").EnumerateArray().Select(x => x.GetString()).ShouldBe(["Withdrawing/an overdraft is refused"]);
        map.GetProperty("questions").EnumerateArray().Select(x => x.GetString()).ShouldBe(["Does a pending deposit count?"]);

        slice.GetProperty("ruleHotspots").EnumerateArray().Single().GetProperty("rule").GetString().ShouldBe("A frozen account refuses every withdrawal");
        slice.GetProperty("hotspots").EnumerateArray().Single(x => x.GetProperty("isQuestion").GetBoolean())
            .GetProperty("text").GetString().ShouldBe("Does a pending deposit count?");
        slice.GetProperty("inferredHints")[0].GetProperty("value").GetString().ShouldBe("Account");
        slice.GetProperty("inferredHintHotspots").GetArrayLength().ShouldBe(1);
    }

    // ---- bobcat#861: specification bodies (jasperfx#1300) survive the store and the merge -------------------

    [Fact]
    public void a_specifications_body_rides_the_merge_and_a_body_less_entry_takes_the_other_sides()
    {
        // The import's half: the board's example as the Declared rung's body (what import-event-model --url pushes)
        const string importHalf =
            """
            {
              "name": "Courses",
              "slices": [
                {
                  "name": "SubscribeStudent",
                  "pattern": "Command",
                  "specifications": [
                    {
                      "identity": "SubscribeStudent/a seat is taken",
                      "resolvedTypes": [],
                      "body": {
                        "givenEvents": [{ "event": "CourseDefined", "values": { "capacity": "10" } }],
                        "act": { "kind": "MessageReceived", "subject": "SubscribeStudent", "values": { "courseId": "c-1" } },
                        "outcomes": [{ "kind": "EventEmitted", "subject": "StudentSubscribed" }]
                      }
                    },
                    { "identity": "SubscribeStudent/a full course refuses", "resolvedTypes": [], "body": { "outcomes": [{ "kind": "Refusal", "reason": "Course is full", "refusalKind": "Refused" }] } }
                  ]
                }
              ]
            }
            """;

        // The spec half: the generated source carries the same identity with resolved types and no body
        const string specsHalf =
            """
            {
              "name": "Courses",
              "slices": [
                {
                  "name": "SubscribeStudent",
                  "specifications": [{ "identity": "SubscribeStudent/a seat is taken", "resolvedTypes": [{ "name": "SubscribeStudent", "fullName": "Courses.SubscribeStudent", "assemblyName": "Courses" }] }]
                }
              ]
            }
            """;

        // Both halves sit on the Declared rung, so the identity-keyed union keeps the FIRST entry per identity; the
        // specs half is pushed first so that entry is the body-less one, and the merge has a body to carry onto it
        var store = new EventModelStore(_dataPath);
        store.TryStore(specsHalf, "specs").ShouldBeNull();
        store.TryStore(importHalf, "import").ShouldBeNull();

        var merged = JsonDocument.Parse(store.Read()!).RootElement;
        var specifications = merged.GetProperty("slices")[0].GetProperty("specifications").EnumerateArray().ToList();
        specifications.Count.ShouldBe(2);

        // The entry the specs stamped (with its resolved types) took the import's body for the same identity
        var seat = specifications.Single(x => x.GetProperty("identity").GetString() == "SubscribeStudent/a seat is taken");
        seat.GetProperty("resolvedTypes").GetArrayLength().ShouldBe(1);
        var body = seat.GetProperty("body");
        body.GetProperty("act").GetProperty("kind").GetString().ShouldBe("MessageReceived");
        body.GetProperty("act").GetProperty("values").GetProperty("courseId").GetString().ShouldBe("c-1");
        body.GetProperty("givenEvents")[0].GetProperty("event").GetString().ShouldBe("CourseDefined");
        body.GetProperty("outcomes")[0].GetProperty("subject").GetString().ShouldBe("StudentSubscribed");

        // The example only the board had keeps its body, and the renderer's PascalCase enum names are kept
        specifications.Single(x => x.GetProperty("identity").GetString() == "SubscribeStudent/a full course refuses")
            .GetProperty("body").GetProperty("outcomes")[0].GetProperty("refusalKind").GetString().ShouldBe("Refused");

        // No hotspot: a body is an example, never a disagreement
        merged.GetProperty("slices")[0].GetProperty("hotspots").GetArrayLength().ShouldBe(0);
    }

    // bobcat#878 — a host composing the console takes a half out of a model, and says how many slices each
    // half brought, from the store's public surface.

    private static string half(string name, params string[] slices)
        => $$"""{ "name": "{{name}}", "slices": [{{string.Join(", ", slices.Select(x => $$"""{ "name": "{{x}}", "projectionTypes": [], "readModelTypes": [] }"""))}}] }""";

    private static string[] slicesOf(string? json)
        => JsonDocument.Parse(json!).RootElement.GetProperty("slices").EnumerateArray()
            .Select(x => x.GetProperty("name").GetString()!).Order().ToArray();

    [Fact]
    public void each_half_says_how_many_slices_it_brought_beside_the_merged_count()
    {
        var store = new EventModelStore(_dataPath);
        store.TryStore(half("Wallets", "CreditWallet", "DebitWallet", "OpenWallet")).ShouldBeNull();
        store.TryStore(half("Wallets", "CreditWallet", "WalletBalance"), "Wallets-Tests").ShouldBeNull();

        var model = store.Models().ShouldHaveSingleItem();
        model.Slices.ShouldBe(4, "the merge folds CreditWallet into one slice");
        model.Sources.Single(s => s.Source == EventModelStore.DefaultSource).Slices.ShouldBe(3);
        model.Sources.Single(s => s.Source == "Wallets-Tests").Slices.ShouldBe(2);
    }

    [Fact]
    public void removing_one_half_leaves_the_other_and_the_merge_reads_without_it()
    {
        var store = new EventModelStore(_dataPath);
        store.TryStore(half("Wallets", "CreditWallet", "DebitWallet")).ShouldBeNull();
        store.TryStore(half("Wallets", "CreditWallet", "WalletBalance"), "Wallets-Tests").ShouldBeNull();

        store.Remove("Wallets-Tests").ShouldBeTrue();

        slicesOf(store.Read()).ShouldBe(["CreditWallet", "DebitWallet"]);
        store.Name.ShouldBe("Wallets");
        store.Models().ShouldHaveSingleItem().Sources.ShouldHaveSingleItem().Source.ShouldBe(EventModelStore.DefaultSource);

        // Gone from disk too: a restart does not bring it back.
        var restarted = new EventModelStore(_dataPath);
        slicesOf(restarted.Read()).ShouldBe(["CreditWallet", "DebitWallet"]);
        restarted.Models().ShouldHaveSingleItem().Sources.ShouldHaveSingleItem().Source.ShouldBe(EventModelStore.DefaultSource);
    }

    [Fact]
    public void a_source_name_matches_as_a_push_does_and_an_unknown_half_is_not_removed()
    {
        var store = new EventModelStore(_dataPath);
        store.TryStore(half("Wallets", "CreditWallet"), "Wallets-Tests").ShouldBeNull();

        store.Remove("nope").ShouldBeFalse();
        store.Remove("Wallets-Tests", "Orders").ShouldBeFalse("no model of that name");
        store.Remove("").ShouldBeFalse();

        // Sources are file names, so they match ignoring case, as a re-push replaces one.
        store.Remove("wallets-tests").ShouldBeTrue();
        store.Remove("Wallets-Tests").ShouldBeFalse("already gone");
    }

    [Fact]
    public void a_named_model_loses_only_its_own_half_from_that_source()
    {
        var time = new FakeTimeProvider();
        var store = new EventModelStore(_dataPath, time);
        store.TryStore(half("Wallets", "CreditWallet")).ShouldBeNull();
        time.Advance(TimeSpan.FromMinutes(1));
        store.TryStore(half("Orders", "PlaceOrder")).ShouldBeNull();

        // Both models have a default half; the name says which goes.
        store.Remove(EventModelStore.DefaultSource, "Wallets").ShouldBeTrue();

        store.Read("Wallets").ShouldBeNull();
        slicesOf(store.Read("Orders")).ShouldBe(["PlaceOrder"]);
        store.Name.ShouldBe("Orders");
        store.Models().Select(m => m.Name).ShouldBe(["Orders"]);
    }

    [Fact]
    public void removing_the_last_half_of_the_current_model_makes_the_newest_remaining_model_current()
    {
        var time = new FakeTimeProvider();
        var store = new EventModelStore(_dataPath, time);
        store.TryStore(half("Wallets", "CreditWallet")).ShouldBeNull();
        time.Advance(TimeSpan.FromMinutes(1));
        store.TryStore(half("Orders", "PlaceOrder")).ShouldBeNull();
        store.Name.ShouldBe("Orders");

        // No name: the current model's half, as a bare read means the current model.
        store.Remove(EventModelStore.DefaultSource).ShouldBeTrue();

        store.Name.ShouldBe("Wallets");
        slicesOf(store.Read()).ShouldBe(["CreditWallet"]);

        store.Remove(EventModelStore.DefaultSource).ShouldBeTrue();
        store.Name.ShouldBeNull();
        store.Read().ShouldBeNull();
        store.Models().ShouldBeEmpty();
        new EventModelStore(_dataPath).Models().ShouldBeEmpty();
    }

    [Fact]
    public void the_next_push_from_a_removed_source_brings_its_half_back()
    {
        var store = new EventModelStore(_dataPath);
        store.TryStore(half("Wallets", "CreditWallet")).ShouldBeNull();
        store.TryStore(half("Wallets", "WalletBalance"), "Wallets-Tests").ShouldBeNull();
        store.Remove("Wallets-Tests").ShouldBeTrue();

        store.TryStore(half("Wallets", "WalletBalance"), "Wallets-Tests").ShouldBeNull();

        slicesOf(store.Read()).ShouldBe(["CreditWallet", "WalletBalance"]);
    }
}
