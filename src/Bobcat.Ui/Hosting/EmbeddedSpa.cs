using Microsoft.Extensions.FileProviders;

namespace Bobcat.Ui.Hosting;

/// <summary>
/// Serves the Vue SPA from resources embedded by the csproj's EmbedFrontend path — the
/// CritterWatch EmbeddedSpaMiddleware pattern, minus its sub-path mounting (the SPA owns the
/// root). When nothing is embedded (a plain dev build, where Vite serves the frontend), the whole
/// thing no-ops.
/// </summary>
/// <remarks>
/// The Bobcat.Ui package always carries the page (bobcat#871). A host composing the console calls
/// this only when Bobcat's page is the one it serves: the page is built for the root and falls
/// back to its own index.html for every unmatched GET outside <c>/api</c>, so it cannot share a
/// host with a second single-page application. A host with a page of its own leaves this call out
/// and keeps the endpoints.
/// </remarks>
public static class EmbeddedSpa
{
    public static IApplicationBuilder UseBobcatUiSpa(this IApplicationBuilder app) => app.UseBobcatUiSpa(theme: null);

    /// <summary>
    /// Serve the page with a theme forced on it (bobcat#899, <c>bobcat ui --theme</c>): light, dark or
    /// system, written into the page as <c>&lt;meta name="bobcat-theme"&gt;</c> so it wins over the
    /// pick a browser remembers. Null serves the page as built, where the browser's pick or the
    /// operating system decides.
    /// </summary>
    public static IApplicationBuilder UseBobcatUiSpa(this IApplicationBuilder app, string? theme)
    {
        var forced = UiTheme.Parse(theme);

        var assembly = typeof(EmbeddedSpa).Assembly;
        var prefix = resolveResourcePrefix(assembly);

        var loaded = loadIndexHtml(assembly, prefix);
        if (loaded == null) return app;

        var indexHtml = UiTheme.WriteInto(loaded, forced);

        // `/index.html` by name would otherwise be served from the embedded file as built, without
        // the forced theme; every other route reaches the page through the fallback below.
        app.Use(async (context, next) =>
        {
            if (HttpMethods.IsGet(context.Request.Method) && context.Request.Path.Equals("/index.html", StringComparison.OrdinalIgnoreCase))
            {
                context.Response.ContentType = "text/html";
                await context.Response.Body.WriteAsync(indexHtml);
                return;
            }

            await next();
        });

        app.UseStaticFiles(new StaticFileOptions
        {
            FileProvider = new EmbeddedFileProvider(assembly, prefix)
        });

        // SPA fallback: any unmatched GET that isn't an API route gets index.html, so the Vue
        // Router's history-mode routes (/runs/{id}) survive a hard refresh.
        app.Use(async (context, next) =>
        {
            await next();

            if (context.Response.StatusCode == 404
                && !context.Response.HasStarted
                && HttpMethods.IsGet(context.Request.Method)
                && !context.Request.Path.StartsWithSegments("/api"))
            {
                context.Response.StatusCode = 200;
                context.Response.ContentType = "text/html";
                await context.Response.Body.WriteAsync(indexHtml);
            }
        });

        return app;
    }

    /// <summary>
    /// Embedded names are "{RootNamespace}.wwwroot.&lt;path&gt;" — derive the prefix from the actual
    /// manifest rather than assuming the assembly name, the lesson CritterWatch learned when a
    /// second package flavor pinned RootNamespace away from its assembly name.
    /// </summary>
    private static string resolveResourcePrefix(System.Reflection.Assembly assembly)
    {
        const string indexSuffix = ".wwwroot.index.html";
        foreach (var name in assembly.GetManifestResourceNames())
        {
            if (name.EndsWith(indexSuffix, StringComparison.Ordinal))
            {
                return name[..^".index.html".Length];
            }
        }

        return assembly.GetName().Name + ".wwwroot";
    }

    private static byte[]? loadIndexHtml(System.Reflection.Assembly assembly, string prefix)
    {
        using var stream = assembly.GetManifestResourceStream(prefix + ".index.html");
        if (stream == null) return null;

        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }
}
