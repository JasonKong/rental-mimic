namespace RentalMimic.Api.Infrastructure;

/// <summary>The application's environments besides ASP.NET Core's own.</summary>
public static class AppEnvironments
{
    /// <summary>The demo container: plain HTTP on localhost, migrated and seeded when it starts.</summary>
    public const string Demo = "Demo";

    public static bool IsDemo(this IHostEnvironment environment) => environment.IsEnvironment(Demo);

    /// <summary>
    /// True while the build starts the app only to write its OpenAPI document, in Production with
    /// no settings; checks that need a real deployment's settings let that run through.
    /// </summary>
    public static bool IsWritingOpenApiDocument =>
        System.Reflection.Assembly.GetEntryAssembly()?.GetName().Name == "GetDocument.Insider";
}
