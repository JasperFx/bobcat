using System.Text.Json;
using Bobcat.Ui.EventModel;
using Shouldly;

namespace Bobcat.Ui.Tests;

/// <summary>
/// Event Model labels (JasperFx 3.20's <c>[EventModelLabel]</c>): the code stays in English, the model shows the
/// domain's own words. The store keeps the labels a push carries on types and fields, the slice label is computed
/// again on every read, a merge carries a label to a card whose source sent none, and an unlabelled push goes in
/// and out as it always has.
/// </summary>
public class EventModelLabelStoreTests : IDisposable
{
    private readonly string _dataPath = Path.Combine(Path.GetTempPath(), $"bobcat-event-model-labels-{Guid.NewGuid():N}");

    public void Dispose()
    {
        try { Directory.Delete(_dataPath, recursive: true); } catch { }
    }

    /// <summary>The application's half: German labels on the command, the event, the read model and two fields.</summary>
    private const string labelledCourses =
        """
        {
          "name": "Courses",
          "shapes": [
            {
              "type": { "name": "SubscribeStudent", "fullName": "Courses.SubscribeStudent", "assemblyName": "Courses", "label": "Kurs belegen" },
              "fields": [
                { "name": "CourseId", "type": { "name": "String", "fullName": "System.String", "assemblyName": "System.Private.CoreLib" }, "label": "Kurs" },
                { "name": "StudentId", "type": { "name": "String", "fullName": "System.String", "assemblyName": "System.Private.CoreLib" }, "label": "Studierende" },
                { "name": "Note", "type": { "name": "String", "fullName": "System.String", "assemblyName": "System.Private.CoreLib" } }
              ]
            }
          ],
          "slices": [
            {
              "name": "SubscribeStudent",
              "pattern": "Command",
              "commandType": { "name": "SubscribeStudent", "fullName": "Courses.SubscribeStudent", "assemblyName": "Courses", "label": "Kurs belegen" },
              "emittedEvents": [{ "name": "StudentSubscribed", "fullName": "Courses.StudentSubscribed", "assemblyName": "Courses", "label": "Kurs belegt" }],
              "reads": [{ "kind": "Projection", "type": { "name": "CourseCapacity", "fullName": "Courses.CourseCapacity", "assemblyName": "Courses", "label": "Kursplätze" }, "tag": "courseId", "member": "CourseId" }],
              "specifications": []
            },
            {
              "name": "CourseCatalogue",
              "pattern": "View",
              "readModelTypes": [{ "name": "CourseCatalogue", "fullName": "Courses.CourseCatalogue", "assemblyName": "Courses" }],
              "specifications": []
            }
          ]
        }
        """;

    /// <summary>The same model without a single label: what every producer before labels pushed.</summary>
    private static string unlabelled()
    {
        var node = System.Text.Json.Nodes.JsonNode.Parse(labelledCourses)!;
        strip(node);
        return node.ToJsonString();

        static void strip(System.Text.Json.Nodes.JsonNode? n)
        {
            switch (n)
            {
                case System.Text.Json.Nodes.JsonObject o:
                    o.Remove("label");
                    foreach (var (_, child) in o.ToList()) strip(child);
                    break;
                case System.Text.Json.Nodes.JsonArray a:
                    foreach (var child in a) strip(child);
                    break;
            }
        }
    }

    private static JsonElement slice(JsonElement model, string name)
        => model.GetProperty("slices").EnumerateArray().Single(s => s.GetProperty("name").GetString() == name);

    private static string? labelOf(JsonElement element)
        => element.TryGetProperty("label", out var label) ? label.GetString() : null;

    [Fact]
    public void the_labels_on_types_and_fields_round_trip_through_the_store_and_a_restart()
    {
        var store = new EventModelStore(_dataPath);
        store.TryStore(labelledCourses).ShouldBeNull();

        foreach (var json in new[] { store.Read()!, new EventModelStore(_dataPath).Read()! })
        {
            var model = JsonDocument.Parse(json).RootElement;
            var subscribe = slice(model, "SubscribeStudent");

            // The name stays the identity, the label is what the canvas shows
            subscribe.GetProperty("name").GetString().ShouldBe("SubscribeStudent");
            labelOf(subscribe).ShouldBe("Kurs belegen");
            labelOf(subscribe.GetProperty("commandType")).ShouldBe("Kurs belegen");
            labelOf(subscribe.GetProperty("emittedEvents")[0]).ShouldBe("Kurs belegt");
            labelOf(subscribe.GetProperty("reads")[0].GetProperty("type")).ShouldBe("Kursplätze");

            // The computed cards carry the label beside the code name the renderer keys on
            var command = subscribe.GetProperty("elements").EnumerateArray().Single(e => e.GetProperty("kind").GetString() == "Command");
            labelOf(command).ShouldBe("Kurs belegen");
            command.GetProperty("type").GetProperty("name").GetString().ShouldBe("SubscribeStudent");

            var fields = model.GetProperty("shapes")[0].GetProperty("fields");
            fields.EnumerateArray().Select(labelOf).ShouldBe(["Kurs", "Studierende", null]);
            fields.EnumerateArray().Select(f => f.GetProperty("name").GetString()).ShouldBe(["CourseId", "StudentId", "Note"]);

            // A slice whose types carry no label has none
            labelOf(slice(model, "CourseCatalogue")).ShouldBeNull();
        }
    }

    [Fact]
    public void a_merge_with_an_unlabelled_half_keeps_the_labels_and_lends_them_to_its_cards()
    {
        // The spec half knows the slice by its code name only, and declares the command without a label
        const string specsHalf =
            """
            {
              "name": "Courses",
              "slices": [
                {
                  "name": "SubscribeStudent",
                  "commandType": { "name": "SubscribeStudent", "fullName": "Courses.SubscribeStudent", "assemblyName": "Courses" },
                  "specifications": [{ "identity": "Subscribing/a free seat is taken", "resolvedTypes": [] }]
                }
              ]
            }
            """;

        var store = new EventModelStore(_dataPath);
        store.TryStore(specsHalf, "specs").ShouldBeNull();
        store.TryStore(labelledCourses).ShouldBeNull();

        var merged = JsonDocument.Parse(store.Read()!).RootElement;
        var subscribe = slice(merged, "SubscribeStudent");

        subscribe.GetProperty("specifications")[0].GetProperty("identity").GetString().ShouldBe("Subscribing/a free seat is taken");
        labelOf(subscribe).ShouldBe("Kurs belegen");
        labelOf(subscribe.GetProperty("commandType")).ShouldBe("Kurs belegen");
        labelOf(subscribe.GetProperty("emittedEvents")[0]).ShouldBe("Kurs belegt");
        merged.GetProperty("shapes")[0].GetProperty("fields")[0].GetProperty("label").GetString().ShouldBe("Kurs");

        // One label per type, so nothing disagrees
        if (subscribe.TryGetProperty("hotspots", out var hotspots))
        {
            hotspots.EnumerateArray().Select(h => h.GetProperty("origin").GetString()).ShouldNotContain("SourceDisagreement");
        }
    }

    /// <summary>
    /// The application's half as Wolverine exports it (its slices stamped <c>Derived</c>), with the command labelled
    /// <paramref name="commandLabel"/>.
    /// </summary>
    private static string appHalf(string commandLabel)
    {
        var node = System.Text.Json.Nodes.JsonNode.Parse(labelledCourses.Replace("\"Kurs belegen\"", $"\"{commandLabel}\""))!;
        foreach (var s in node["slices"]!.AsArray()) s!["provenance"] = "Derived";
        return node.ToJsonString();
    }

    /// <summary>
    /// The spec half as a spec assembly's generated source sends it: unstamped, its slices in the order of the
    /// spec files, and the command's label read from the same attribute.
    /// </summary>
    private static string specsHalf(string commandLabel) =>
        $$"""
        {
          "name": "Courses",
          "slices": [
            {
              "name": "CourseCatalogue",
              "readModelTypes": [{ "name": "CourseCatalogue", "fullName": "Courses.CourseCatalogue", "assemblyName": "Courses" }],
              "specifications": [{ "identity": "Catalogue/lists every course", "resolvedTypes": [] }]
            },
            {
              "name": "SubscribeStudent",
              "commandType": { "name": "SubscribeStudent", "fullName": "Courses.SubscribeStudent", "assemblyName": "Courses", "label": "{{commandLabel}}" },
              "specifications": [{ "identity": "Subscribing/a free seat is taken", "resolvedTypes": [] }]
            }
          ]
        }
        """;

    private static string[] sliceNames(JsonElement model)
        => model.GetProperty("slices").EnumerateArray().Select(s => s.GetProperty("name").GetString()!).ToArray();

    private static string[] labelHotspots(JsonElement slice)
        => slice.TryGetProperty("hotspots", out var hotspots)
            ? hotspots.EnumerateArray().Select(h => h.GetProperty("text").GetString()!).Where(t => t.StartsWith("Label of")).ToArray()
            : [];

    [Fact]
    public void the_newest_push_decides_a_renamed_label_and_the_slices_keep_their_order()
    {
        var time = new Bobcat.Supervisor.Tests.FakeTimeProvider();
        var store = new EventModelStore(_dataPath, time);

        // Both halves agree; the application pushed first, so its slice order is the canvas's
        store.TryStore(appHalf("Kurs belegen")).ShouldBeNull();
        time.Advance(TimeSpan.FromMinutes(1));
        store.TryStore(specsHalf("Kurs belegen"), "specs").ShouldBeNull();
        var order = sliceNames(JsonDocument.Parse(store.Read()!).RootElement);
        order.ShouldBe(["SubscribeStudent", "CourseCatalogue"]);

        // The label is renamed in the code. The specs run first: their label shows, though the spec half is unstamped
        time.Advance(TimeSpan.FromMinutes(1));
        store.TryStore(specsHalf("Kurs buchen"), "specs").ShouldBeNull();
        var model = JsonDocument.Parse(store.Read()!).RootElement;
        labelOf(slice(model, "SubscribeStudent").GetProperty("commandType")).ShouldBe("Kurs buchen");
        labelOf(slice(model, "SubscribeStudent")).ShouldBe("Kurs buchen");
        sliceNames(model).ShouldBe(order);
        // The stale half shows where the label does, until it is pushed again
        labelHotspots(slice(model, "SubscribeStudent")).ShouldHaveSingleItem().ShouldStartWith("Label of SubscribeStudent:");

        // Renamed again, and this time only the application pushes, as `dotnet watch` or `push-model` would
        time.Advance(TimeSpan.FromMinutes(1));
        store.TryStore(appHalf("Kurs wählen")).ShouldBeNull();
        model = JsonDocument.Parse(store.Read()!).RootElement;
        labelOf(slice(model, "SubscribeStudent").GetProperty("commandType")).ShouldBe("Kurs wählen");
        model.GetProperty("shapes")[0].GetProperty("type").GetProperty("label").GetString().ShouldBe("Kurs wählen");
        sliceNames(model).ShouldBe(order);
        labelHotspots(slice(model, "SubscribeStudent")).ShouldHaveSingleItem();

        // Once both halves carry the new label, nothing disagrees
        time.Advance(TimeSpan.FromMinutes(1));
        store.TryStore(specsHalf("Kurs wählen"), "specs").ShouldBeNull();
        model = JsonDocument.Parse(store.Read()!).RootElement;
        labelOf(slice(model, "SubscribeStudent")).ShouldBe("Kurs wählen");
        model.GetProperty("slices").EnumerateArray().SelectMany(labelHotspots).ShouldBeEmpty();
    }

    [Fact]
    public void an_unlabelled_push_reads_by_its_code_names_as_before_labels()
    {
        var store = new EventModelStore(_dataPath);
        store.TryStore(unlabelled()).ShouldBeNull();

        var model = JsonDocument.Parse(store.Read()!).RootElement;
        var subscribe = slice(model, "SubscribeStudent");

        // No label on the slice, its types or the fields: the wire is what it was
        subscribe.TryGetProperty("label", out _).ShouldBeFalse();
        subscribe.GetProperty("commandType").TryGetProperty("label", out _).ShouldBeFalse();
        subscribe.GetProperty("emittedEvents")[0].TryGetProperty("label", out _).ShouldBeFalse();
        model.GetProperty("shapes")[0].GetProperty("fields").EnumerateArray().Select(labelOf).ShouldBe([null, null, null]);

        // The cards' display text stays the code name, as it always was
        subscribe.GetProperty("elements").EnumerateArray().Select(labelOf).ShouldBe(["SubscribeStudent", "StudentSubscribed"]);
        subscribe.GetProperty("reads")[0].GetProperty("type").TryGetProperty("label", out _).ShouldBeFalse();
    }
}
