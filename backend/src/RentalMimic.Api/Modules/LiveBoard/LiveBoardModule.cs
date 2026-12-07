using Microsoft.EntityFrameworkCore.Diagnostics;

namespace RentalMimic.Api.Modules.LiveBoard;

public static class LiveBoardModule
{
    public static IServiceCollection AddLiveBoardModule(this IServiceCollection services)
    {
        services.AddSignalR();
        services.AddSingleton<BoardWatchers>();
        services.AddScoped<BoardChanges>();
        services.AddScoped<IInterceptor>(provider => provider.GetRequiredService<BoardChanges>());
        return services;
    }

    /// <summary>The hub is under <c>/api</c>, for the same cookie and the same proxy, but not in the OpenAPI document.</summary>
    public static IEndpointRouteBuilder MapLiveBoardModule(this IEndpointRouteBuilder app)
    {
        app.MapHub<BoardHub>(BoardHub.Path);
        return app;
    }
}
