namespace RentalMimic.Api.Infrastructure;

/// <summary>The application's environments besides ASP.NET Core's own.</summary>
public static class AppEnvironments
{
    /// <summary>The demo container: plain HTTP on localhost, migrated and seeded when it starts.</summary>
    public const string Demo = "Demo";

    public static bool IsDemo(this IHostEnvironment environment) => environment.IsEnvironment(Demo);
}
