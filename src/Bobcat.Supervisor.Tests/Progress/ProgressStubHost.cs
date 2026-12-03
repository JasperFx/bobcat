using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;

namespace Bobcat.Supervisor.Tests.Progress;

/// <summary>
/// A stub of critterstack's documented progress wire (critterstack docs/reference/progress.md,
/// contract version 1), on a loopback port the OS assigns: never the live console on 5525. It keeps
/// what the contract's answers depend on — which ids exist, under which name, and which are finished —
/// and records every request in arrival order.
/// </summary>
internal sealed class ProgressStubHost : IDisposable
{
    private readonly HttpListener _listener = new();
    private readonly List<(string Path, JsonObject Body)> _requests = [];
    private readonly Dictionary<string, (string Name, bool Finished)> _progress = new(StringComparer.Ordinal);

    /// <param name="hasProgressRoutes">False models a plain <c>bobcat ui</c>: every progress route is a 404.</param>
    public ProgressStubHost(bool hasProgressRoutes = true)
    {
        HasProgressRoutes = hasProgressRoutes;
        HttpListenerException? last = null;
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var port = freePort();
            Url = $"http://127.0.0.1:{port}";
            _listener = new HttpListener();
            _listener.Prefixes.Add($"{Url}/");
            try
            {
                _listener.Start();
                _ = Task.Run(loop);
                return;
            }
            catch (HttpListenerException e)
            {
                last = e;
                ((IDisposable)_listener).Dispose();
            }
        }

        throw new InvalidOperationException("Could not bind a loopback port for the progress stub", last);
    }

    public string Url { get; } = "";

    public bool HasProgressRoutes { get; }

    public IReadOnlyList<(string Path, JsonObject Body)> Requests
    {
        get { lock (_requests) return _requests.ToArray(); }
    }

    /// <summary>Mark a progress finished from elsewhere, so the next report is a 409.</summary>
    public void FinishElsewhere(string id)
    {
        lock (_requests) _progress[id] = (_progress.GetValueOrDefault(id).Name ?? "", true);
    }

    private static int freePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private async Task loop()
    {
        while (_listener.IsListening)
        {
            HttpListenerContext context;
            try
            {
                context = await _listener.GetContextAsync();
            }
            catch
            {
                return;
            }

            try
            {
                using var reader = new StreamReader(context.Request.InputStream, Encoding.UTF8);
                var text = await reader.ReadToEndAsync();
                var path = context.Request.Url!.AbsolutePath;
                var body = string.IsNullOrWhiteSpace(text) ? new JsonObject() : JsonNode.Parse(text)!.AsObject();
                var (status, answer) = handle(context.Request.HttpMethod, path, body);

                var bytes = Encoding.UTF8.GetBytes(answer.ToJsonString());
                context.Response.StatusCode = status;
                context.Response.ContentType = "application/json";
                await context.Response.OutputStream.WriteAsync(bytes);
                context.Response.Close();
            }
            catch
            {
                try { context.Response.Abort(); } catch { }
            }
        }
    }

    private (int Status, JsonObject Answer) handle(string method, string path, JsonObject body)
    {
        lock (_requests)
        {
            _requests.Add((path, body));
            if (!HasProgressRoutes || method != "POST") return (404, new JsonObject { ["error"] = "not found" });

            var segments = path.Trim('/').Split('/');
            // POST /api/progress
            if (segments is ["api", "progress"])
            {
                var id = body["id"]?.GetValue<string>() ?? "minted";
                var name = body["name"]?.GetValue<string>() ?? "";
                if (_progress.TryGetValue(id, out var existing) && (existing.Finished || existing.Name != name))
                    return (409, error("that id is finished or open under another name"));

                var started = !_progress.ContainsKey(id);
                _progress[id] = (name, false);
                return (200, new JsonObject { ["v"] = 1, ["id"] = id, ["recorded"] = true, ["started"] = started });
            }

            // POST /api/progress/{id}/{steps|report|finish}
            if (segments is ["api", "progress", var progressId, var verb])
            {
                if (!_progress.TryGetValue(progressId, out var progress)) return (404, error("no progress with that id"));

                if (verb == "finish")
                {
                    _progress[progressId] = (progress.Name, true);
                    return (200, new JsonObject { ["v"] = 1, ["id"] = progressId, ["recorded"] = !progress.Finished });
                }

                if (progress.Finished) return (409, error("the progress is finished"));
                if (verb == "report" && body["step"] is null && body["message"] is null) return (400, error("a report names a step or a message"));
                return (200, new JsonObject { ["v"] = 1, ["id"] = progressId, ["recorded"] = true });
            }

            return (404, error("not found"));
        }
    }

    private static JsonObject error(string message) => new() { ["v"] = 1, ["error"] = message };

    public void Dispose()
    {
        try { _listener.Stop(); } catch { }
        try { ((IDisposable)_listener).Dispose(); } catch { }
    }
}
