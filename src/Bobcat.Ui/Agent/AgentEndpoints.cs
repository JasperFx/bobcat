using System.Text.Json;
using Bobcat.Ui.EventModel;
using Bobcat.Ui.Runs;
using Wolverine.Http;

namespace Bobcat.Ui.Agent;

/// <summary>
/// <see cref="AgentQueries"/> over HTTP, for the <c>bobcat</c> CLI's query commands (bobcat#524).
/// Every answer is JSON; a <c>{ "error": … }</c> answer is a 400, so a caller can tell a refusal
/// from a result without reading the body. Read-only, like the board.
/// </summary>
public static class AgentEndpoints
{
    /// <summary>Kept with this exact signature for a host compiled against an earlier Bobcat.Ui; the endpoint is the overload below.</summary>
    public static IResult Runs(MonitorRunRegistry registry)
        => Runs(registry, session: null);

    /// <summary>Every run, or only the runs one agent session started (bobcat#881).</summary>
    [WolverineGet("/api/agent/runs")]
    public static IResult Runs(MonitorRunRegistry registry, string? session = null)
        => answer(AgentQueries.ListRuns(registry, session));

    [WolverineGet("/api/agent/run-status")]
    public static async Task<IResult> RunStatus(MonitorRunRegistry registry, CancellationToken cancellation, string? runId = null)
        => answer(await AgentQueries.RunStatus(registry, runId, cancellation));

    [WolverineGet("/api/agent/failing-tests")]
    public static async Task<IResult> FailingTests(MonitorRunRegistry registry, CancellationToken cancellation, string? runId = null)
        => answer(await AgentQueries.FailingTests(registry, runId, cancellation));

    [WolverineGet("/api/agent/failing-spec")]
    public static async Task<IResult> FailingSpec(
        MonitorRunRegistry registry, EventModelStore store, CancellationToken cancellation, string? runId = null, string? uid = null)
        => answer(await AgentQueries.FailingSpec(registry, store, runId, uid, cancellation));

    [WolverineGet("/api/agent/flaky-ledger")]
    public static IResult FlakyLedger(MonitorRunRegistry registry, string? runId = null)
        => answer(AgentQueries.FlakyLedger(registry, runId));

    [WolverineGet("/api/agent/event-model")]
    public static IResult EventModel(EventModelStore store, string? slice = null, string? domain = null)
        => answer(AgentQueries.EventModel(store, slice, domain));

    [WolverineGet("/api/agent/slice-coverage")]
    public static IResult SliceCoverage(EventModelStore store, MonitorRunRegistry registry)
        => answer(AgentQueries.SliceCoverage(store, registry));

    /// <summary><c>ctrf</c> (the default), <c>junit</c> or <c>cucumber-messages</c>, for the most recent run unless one is named.</summary>
    [WolverineGet("/api/agent/export")]
    public static async Task<IResult> Export(MonitorRunRegistry registry, CancellationToken cancellation, string? runId = null, string? format = null)
    {
        var rendered = await AgentQueries.ExportRun(registry, runId, format ?? "ctrf", cancellation);
        if (IsError(rendered)) return Results.Content(rendered, "application/json", statusCode: StatusCodes.Status400BadRequest);

        return Results.Content(rendered, AgentQueries.ExportFormats.GetValueOrDefault(format ?? "ctrf", "application/json"));
    }

    /// <summary>Block until a run settles (at most an hour); see <see cref="AgentQueries.AwaitRunCompletion"/>.</summary>
    [WolverineGet("/api/agent/await-run")]
    public static async Task<IResult> AwaitRun(MonitorRunRegistry registry, HttpContext context, string? runId = null, int timeoutSeconds = 600)
        => answer(await AgentQueries.AwaitRunCompletion(registry, runId, timeoutSeconds, context.RequestAborted));

    /// <summary>True when <paramref name="json"/> is an <c>{ "error": … }</c> object.</summary>
    public static bool IsError(string json)
    {
        if (!json.TrimStart().StartsWith('{')) return false;

        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.ValueKind == JsonValueKind.Object
                   && document.RootElement.TryGetProperty("error", out _)
                   && document.RootElement.EnumerateObject().Count() == 1;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static IResult answer(string json)
        => Results.Content(json, "application/json",
            statusCode: IsError(json) ? StatusCodes.Status400BadRequest : StatusCodes.Status200OK);
}
