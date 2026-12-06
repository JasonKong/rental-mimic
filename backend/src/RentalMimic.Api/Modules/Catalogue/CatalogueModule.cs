namespace RentalMimic.Api.Modules.Catalogue;

public static class CatalogueModule
{
    public static IServiceCollection AddCatalogueModule(this IServiceCollection services) => services;

    public static RouteGroupBuilder MapCatalogueModule(this RouteGroupBuilder api) =>
        api.MapCategories().MapProducts().MapAssets();
}
