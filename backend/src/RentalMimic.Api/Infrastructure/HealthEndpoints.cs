using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure.Data;

namespace RentalMimic.Api.Infrastructure;

public sealed record HealthResponse(string Status);

public static class HealthEndpoints
{
    /// <summary>How long the readiness check waits for the database before it answers 503.</summary>
    private static readonly TimeSpan ReadyTimeout = TimeSpan.FromSeconds(5);

    /// <summary>
    /// <c>/health</c> for people and scripts; <c>/health/live</c> (the process answers) and
    /// <c>/health/ready</c> (the database answers too) for a host's probes (M14). The probes are
    /// left out of the OpenAPI document: no client calls them.
    /// </summary>
    public static RouteGroupBuilder MapHealth(this RouteGroupBuilder api)
    {
        api.MapGet("/health", () => TypedResults.Ok(new HealthResponse("ok")))
            .WithName("GetHealth")
            .WithTags("Health")
            .AllowAnonymous();

        api.MapGet("/health/live", () => TypedResults.Ok(new HealthResponse("ok")))
            .ExcludeFromDescription()
            .AllowAnonymous();

        api.MapGet("/health/ready", async (AppDbContext db, CancellationToken ct) =>
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(ReadyTimeout);
                try
                {
                    _ = await db.Database.ExecuteSqlRawAsync("SELECT 1", timeout.Token);
                    return Results.Json(new HealthResponse("ok"));
                }
                catch (Exception) when (!ct.IsCancellationRequested)
                {
                    return Results.Json(new HealthResponse("unavailable"), statusCode: StatusCodes.Status503ServiceUnavailable);
                }
            })
            .ExcludeFromDescription()
            .AllowAnonymous();
        return api;
    }
}
