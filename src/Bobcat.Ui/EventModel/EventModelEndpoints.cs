using Bobcat.Ui.Contracts;
using Bobcat.Ui.Runs;
using Microsoft.AspNetCore.Http;
using Wolverine;
using Wolverine.Http;

namespace Bobcat.Ui.EventModel;

/// <summary>
/// The Event Model wire (issue #108): a producer pushes the current descriptor —
/// <c>curl -X PUT --data @event-model.json http://localhost:5525/api/event-model</c> with the
/// file Wolverine's <c>event-model</c> export writes — and the SPA's Event Model page reads it
/// back. Like <c>GET /api/runs</c>, this is a public wire contract: the body is a JasperFx
/// <c>EventModelDescriptor</c> in the camelCase/PascalCase-enum shape the shared
/// <c>@jasperfx/event-model-vue</c> renderer types.
/// <para>
/// The other producer needs no step from anyone: since issue #294 a Bobcat run publishes its
/// spec assembly's half here as it attaches to a console, under a source named for the assembly
/// (<c>Bobcat.Monitoring.SpecEventModelPublisher</c>). Before that this comment named "a CI step"
/// as the alternative, and no such step existed anywhere — which is why a real console served a
/// model with no <c>Specifications</c> in it and coloured every slice "no specification bound".
/// </para>
/// </summary>
public static class EventModelEndpoints
{
    /// <summary>
    /// The current descriptor — the model pushed last — or 404 when none has been published yet.
    /// <c>?name=</c> reads that model instead (bobcat#799), and 404s when the console holds none of
    /// that name.
    /// </summary>
    [WolverineGet("/api/event-model")]
    public static IResult Get([NotBody] EventModelStore store, string? name = null)
        => store.Read(string.IsNullOrWhiteSpace(name) ? null : name) is { } json
            ? Results.Content(json, "application/json")
            : Results.NotFound();

    /// <summary>
    /// Every model the console holds (bobcat#799), with each source's last push time and the checkout
    /// it came from, which model the bare read serves, and which the canvas opens on.
    /// </summary>
    [WolverineGet("/api/event-models")]
    public static EventModelListing List([NotBody] EventModelStore store, [NotBody] MonitorRunRegistry registry)
        => EventModelListing.Build(
            store.Models(),
            store.Name,
            registry.All().Select(run => (run.Repository, run.RepositorySlug)));

    /// <summary>
    /// Take one producer's half out of a model (bobcat#878) — <c>?name=</c> names the model, else the current
    /// one — the inverse of <c>PUT /api/event-model/{source}</c>: a half a producer no longer pushes (a renamed
    /// spec assembly, an old build's export) otherwise merges into the canvas forever. 204 when it was
    /// removed, 404 when the model has no half from that source. The next push from the source brings it back.
    /// </summary>
    [WolverineDelete("/api/event-model/{source}")]
    public static async Task<IResult> Remove(
        string source,
        [NotBody] EventModelStore store,
        [NotBody] IMessageBus bus,
        string? name = null)
    {
        var model = string.IsNullOrWhiteSpace(name) ? store.Name : name;
        if (model is null || !store.Remove(source, model)) return Results.NotFound();

        // #169 — an open Event Model page re-fetches, as it does after a push.
        await bus.PublishAsync(new EventModelChanged(model));
        return Results.NoContent();
    }

    /// <summary>
    /// Publish the default source's descriptor — whole document, replacing what that source
    /// published before. 400 with the parse failure when the body is not a descriptor, so a bad
    /// push fails loudly at the push rather than as a blank canvas later.
    /// </summary>
    [WolverinePut("/api/event-model")]
    public static Task<IResult> Put(
        HttpRequest request,
        [NotBody] EventModelStore store,
        [NotBody] IMessageBus bus,
        string? root = null,
        string? repository = null,
        string? branch = null)
        => PutSource(EventModelStore.DefaultSource, request, store, bus, root, repository, branch);

    /// <summary>
    /// Publish ONE producer's contribution to the model (CritterWatch#1212). <c>GET</c> serves the
    /// merge of every source, so the host's <c>event-model</c> export and a spec assembly's
    /// generated source can each push their half and the slices fold together by name.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A re-push replaces only that source, which is what keeps it idempotent — a producer that
    /// renames or drops a slice actually loses it, instead of leaving the old one behind forever.
    /// </para>
    /// <para>
    /// The optional <c>root</c> / <c>repository</c> / <c>branch</c> query parameters say where the half
    /// was produced. Bobcat's runner and <c>import-event-model --url</c> have sent them since bobcat#532
    /// and Wolverine's <c>event-model --url</c> sends them too; since bobcat#799 the console keeps them
    /// with the push time, for the canvas header and the model switcher. A producer that sends none is
    /// stored exactly as before.
    /// </para>
    /// </remarks>
    [WolverinePut("/api/event-model/{source}")]
    public static async Task<IResult> PutSource(
        string source,
        HttpRequest request,
        [NotBody] EventModelStore store,
        [NotBody] IMessageBus bus,
        string? root = null,
        string? repository = null,
        string? branch = null)
    {
        using var reader = new StreamReader(request.Body);
        var body = await reader.ReadToEndAsync(request.HttpContext.RequestAborted);

        var failure = store.TryStore(body, source, EventModelPushOrigin.From(root, repository, branch));
        if (failure is not null)
        {
            return Results.Problem(statusCode: 400, detail: $"Not an EventModelDescriptor: {failure}");
        }

        // #169 — tell any open Event Model page to re-fetch. Only on SUCCESS: a rejected push has
        // not changed what the page would load, and announcing it would make the diagram flicker
        // for a document nobody stored.
        await bus.PublishAsync(new EventModelChanged(store.Name ?? string.Empty));

        return Results.NoContent();
    }
}
