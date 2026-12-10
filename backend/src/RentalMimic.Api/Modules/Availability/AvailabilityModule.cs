namespace RentalMimic.Api.Modules.Availability;

public static class AvailabilityModule
{
    public static IServiceCollection AddAvailabilityModule(this IServiceCollection services) =>
        services
            .AddScoped<IAvailabilityService, AvailabilityService>()
            .AddScoped<HoldExpiry>()
            .AddHostedService<HoldExpiryService>();

    public static RouteGroupBuilder MapAvailabilityModule(this RouteGroupBuilder api) =>
        api.MapAvailabilityQueries().MapHolds().MapMaintenance().MapServices();
}
