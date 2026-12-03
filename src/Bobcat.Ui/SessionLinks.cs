using Wolverine.Http;

namespace Bobcat.Ui;

/// <summary>
/// What the run console shows for the agent session that started a run (bobcat#906): a label, and
/// a link to the composing host's own page for that session. Supplied by the host through
/// <see cref="BobcatUiOptions.DescribeSession"/>; Bobcat knows neither a host's session titles nor
/// its routes.
/// </summary>
/// <param name="Label">What the page shows in place of the session id, e.g. the session's title.</param>
/// <param name="Url">
/// Where the label links: a path on the host (<c>/agents/…</c>) or an <c>http(s)</c> address.
/// Anything else is dropped rather than rendered as a link.
/// </param>
public sealed record RunSessionLink(string Label, string? Url = null);

/// <summary>Asks the composing host what to call one agent session and where its page is.</summary>
/// <param name="session">The run's <c>Session</c>, as its <c>run_started</c> carried it.</param>
/// <param name="services">The request's services, so a host can reach its own stores.</param>
/// <param name="cancellation">The request's cancellation.</param>
/// <returns>The label and link, or null to show the session id as it is.</returns>
public delegate ValueTask<RunSessionLink?> DescribeRunSession(string session, IServiceProvider services, CancellationToken cancellation);

/// <summary>
/// Settings a composing host passes to
/// <see cref="ConsoleComposition.AddBobcatUi(IServiceCollection, IConfiguration, bool, Action{BobcatUiOptions})"/>.
/// The standalone <c>bobcat ui</c> uses none of them.
/// </summary>
public sealed class BobcatUiOptions
{
    /// <summary>
    /// Who ran a run (bobcat#906): turns a run's agent session id into a label and a link to the
    /// host's own page for it. Null — the default — shows the id, shortened, with the whole id as
    /// its tooltip. Called once per session per page load; a throw or a null answer reads as the
    /// default, so a host that cannot describe a session never breaks the board.
    /// </summary>
    public DescribeRunSession? DescribeSession { get; set; }
}

/// <summary>The session link the page asks for, the answer of <c>GET /api/session-links/{session}</c>.</summary>
/// <param name="Session">The session asked about.</param>
/// <param name="Label">The host's label, or null when it gave none.</param>
/// <param name="Url">The host's link, or null when it gave none or gave one the page will not follow.</param>
public sealed record SessionLinkAnswer(string Session, string? Label, string? Url);

/// <summary>The one route over <see cref="BobcatUiOptions.DescribeSession"/>.</summary>
public static class SessionLinkEndpoints
{
    /// <summary>Always 200: with no hook, or a hook that threw or had nothing to say, both members are null.</summary>
    [WolverineGet("/api/session-links/{session}")]
    public static async Task<SessionLinkAnswer> Get(
        string session, BobcatUiOptions options, HttpContext context, ILogger<BobcatUiOptions> logger)
        => await Describe(session, options, context.RequestServices, logger, context.RequestAborted);

    /// <summary>The endpoint's work, apart from HTTP.</summary>
    public static async Task<SessionLinkAnswer> Describe(
        string session, BobcatUiOptions options, IServiceProvider services, ILogger? logger, CancellationToken cancellation)
    {
        if (options.DescribeSession is not { } describe || string.IsNullOrWhiteSpace(session))
            return new SessionLinkAnswer(session, null, null);

        try
        {
            var link = await describe(session, services, cancellation);
            var label = string.IsNullOrWhiteSpace(link?.Label) ? null : link!.Label;
            return new SessionLinkAnswer(session, label, SafeUrl(link?.Url));
        }
        catch (Exception e) when (e is not OperationCanceledException || !cancellation.IsCancellationRequested)
        {
            // A host that cannot say what a session is called must never break the board.
            logger?.LogWarning(e, "DescribeSession threw for session {Session}; showing its id", session);
            return new SessionLinkAnswer(session, null, null);
        }
    }

    /// <summary>
    /// A path on this host or an http(s) address; anything else (<c>javascript:</c>, a
    /// protocol-relative <c>//evil</c>) is not a link the page renders.
    /// </summary>
    public static string? SafeUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        if (url.StartsWith('/') && !url.StartsWith("//")) return url;
        return Uri.TryCreate(url, UriKind.Absolute, out var absolute)
               && (absolute.Scheme == Uri.UriSchemeHttp || absolute.Scheme == Uri.UriSchemeHttps)
            ? url
            : null;
    }
}
