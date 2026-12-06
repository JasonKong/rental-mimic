using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Net.Http.Headers;

namespace RentalMimic.Api.Infrastructure.Http;

/// <summary>
/// In the container image the built SPA is in <c>wwwroot</c>, and the API serves it: its files as
/// they are, and <c>index.html</c> for any other path outside <c>/api</c>, so that a client route
/// such as <c>/orders/11</c> loads the app. <c>/api</c> is left to the API. Without
/// <c>wwwroot/index.html</c>, as in development (where Vite serves the SPA) and in tests, nothing
/// is added.
/// </summary>
public static class SpaHosting
{
    /// <summary>A path outside <c>/api</c> that does not look like a file; <c>/</c> is a default file.</summary>
    private const string ClientRoutes = "{*path:regex(^(?!api(/|$))):nonfile}";

    public static bool ServesSpa(this IWebHostEnvironment environment) =>
        environment.WebRootFileProvider.GetFileInfo("index.html").Exists;

    /// <summary>
    /// Serves the SPA's files, and <c>index.html</c> for <c>/</c>, before authentication, since
    /// signing in needs them. Vite names the files under <c>assets/</c> by their content, so
    /// browsers may keep them for a year; <c>index.html</c> is checked again every time, so a new
    /// image is picked up at once.
    /// </summary>
    public static WebApplication UseSpaFiles(this WebApplication app)
    {
        if (app.Environment.ServesSpa())
        {
            app.UseDefaultFiles();
            app.UseStaticFiles(new StaticFileOptions { OnPrepareResponse = SetCaching });
        }

        return app;
    }

    /// <summary>Answers client routes with <c>index.html</c>, to anyone: the SPA itself asks the user to sign in.</summary>
    public static WebApplication MapSpaFallback(this WebApplication app)
    {
        if (app.Environment.ServesSpa())
        {
            app.MapFallbackToFile(ClientRoutes, "index.html", new StaticFileOptions { OnPrepareResponse = SetCaching })
                .AllowAnonymous()
                .ExcludeFromDescription();
        }

        return app;
    }

    private static void SetCaching(StaticFileResponseContext context)
    {
        var headers = context.Context.Response.Headers;
        headers[HeaderNames.CacheControl] = context.Context.Request.Path.StartsWithSegments("/assets")
            ? "public, max-age=31536000, immutable"
            : "no-cache";
    }
}
