namespace RentalMimic.Api.Infrastructure;

public sealed record HealthResponse(string Status);

public static class HealthEndpoints
{
    public static RouteGroupBuilder MapHealth(this RouteGroupBuilder api)
    {
        api.MapGet("/health", () => TypedResults.Ok(new HealthResponse("ok")))
            .WithName("GetHealth")
            .WithTags("Health")
            .AllowAnonymous();
        return api;
    }
}
