namespace RentalMimic.Api.Modules.Availability;

public static class AvailabilityModule
{
    public static IServiceCollection AddAvailabilityModule(this IServiceCollection services) => services;

    public static RouteGroupBuilder MapAvailabilityModule(this RouteGroupBuilder api) => api;
}
