namespace RentalMimic.Api.Modules.Pricing;

public static class PricingModule
{
    public static IServiceCollection AddPricingModule(this IServiceCollection services) =>
        services.AddScoped<IPricingService, PricingService>();

    public static RouteGroupBuilder MapPricingModule(this RouteGroupBuilder api) => api.MapPriceLists().MapQuotes();
}
