using System.Net;
using System.Net.Sockets;
using System.Text.Json;

namespace Bobcat.Ui.Hosting;

/// <summary>A console found listening at an address: what its <c>/api/ping</c> said.</summary>
/// <param name="Url">The address asked about.</param>
/// <param name="Tool">The <c>tool</c> the ping named. Every host that serves this assembly's endpoints says <c>bobcat</c>.</param>
/// <param name="Version">The <c>version</c> the ping named, or the empty string when it named none.</param>
public sealed record ListeningConsole(string Url, string Tool, string Version);

/// <summary>
/// Asks whether a console already listens at an address, before <c>bobcat ui</c> binds it
/// (bobcat#871).
/// </summary>
/// <remarks>
/// <para>
/// The address every publisher targets has one owner at a time. When that owner is another
/// console (a second <c>bobcat ui</c>, or a host composing this assembly, which serves every route
/// <c>bobcat ui</c> does), a run published there is already being shown, and the right thing for a
/// new <c>bobcat ui</c> is to say so and stop rather than fail on the bind.
/// </para>
/// <para>
/// A console is recognised by the question publishers already ask: <c>GET /api/ping</c> answering
/// 200 with a JSON object naming a <c>tool</c>. Anything else holding the port (another web
/// server, a process that never answers) is not a console and is reported as null, which leaves the
/// bind to fail and say why.
/// </para>
/// </remarks>
public static class ConsoleProbe
{
    /// <summary>How long one loopback connection attempt may take before the port counts as free.</summary>
    public static readonly TimeSpan ConnectTimeout = TimeSpan.FromMilliseconds(500);

    /// <summary>How long a listener has to answer <c>/api/ping</c>. Generous: a console that has only just started is still compiling its endpoints.</summary>
    public static readonly TimeSpan PingTimeout = TimeSpan.FromSeconds(5);

    /// <summary>
    /// The console listening at <paramref name="url"/>, or null when nothing listens there or what
    /// listens there is not a console. Never throws.
    /// </summary>
    public static async Task<ListeningConsole?> Find(string url, CancellationToken cancellation = default)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var address)) return null;

        try
        {
            // Asked first, and apart from the HTTP call, because "nothing is listening" is the
            // ordinary case and must cost nothing: a refused loopback connection is immediate on
            // Linux and macOS but is retried for about two seconds on Windows, so each attempt
            // gets its own short deadline rather than the ping's.
            if (!await anythingListens(address, cancellation)) return null;

            using var client = new HttpClient { BaseAddress = address, Timeout = PingTimeout };
            using var response = await client.GetAsync("/api/ping", cancellation);
            if (!response.IsSuccessStatusCode) return null;

            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellation));
            if (document.RootElement.ValueKind != JsonValueKind.Object) return null;
            if (!document.RootElement.TryGetProperty("tool", out var tool) || tool.ValueKind != JsonValueKind.String) return null;

            var version = document.RootElement.TryGetProperty("version", out var named) && named.ValueKind == JsonValueKind.String
                ? named.GetString()
                : null;

            return new ListeningConsole(url, tool.GetString()!, version ?? "");
        }
        catch (Exception)
        {
            // A reset connection, a timeout, a body that is not JSON: not a console.
            return null;
        }
    }

    private static async Task<bool> anythingListens(Uri address, CancellationToken cancellation)
    {
        IPAddress[] candidates = IPAddress.TryParse(address.Host.Trim('[', ']'), out var literal)
            ? [literal]
            : await Dns.GetHostAddressesAsync(address.Host, cancellation);

        // Every address the name resolves to, at once: a listener on 127.0.0.1 alone must not wait
        // behind a refused ::1.
        var attempts = candidates.Select(candidate => connects(candidate, address.Port, cancellation)).ToArray();
        return (await Task.WhenAll(attempts)).Any(connected => connected);
    }

    private static async Task<bool> connects(IPAddress candidate, int port, CancellationToken cancellation)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(ConnectTimeout);

        try
        {
            using var socket = new Socket(candidate.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
            await socket.ConnectAsync(new IPEndPoint(candidate, port), deadline.Token);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }
}
