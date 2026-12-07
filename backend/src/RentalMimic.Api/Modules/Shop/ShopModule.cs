using RentalMimic.Api.Infrastructure.Security;

namespace RentalMimic.Api.Modules.Shop;

/// <summary>
/// What the storefront reads and, from M12, what customers do there. Its endpoints sit under
/// <c>/api/public</c>; they read the Catalogue and Branches modules and never write to them.
/// </summary>
public static class ShopModule
{
    public const string PublicTag = "Public";

    public static IServiceCollection AddShopModule(this IServiceCollection services) => services;

    /// <summary>The anonymous, read-only endpoints under <c>/api/public</c>, with the public rate limit.</summary>
    public static RouteGroupBuilder MapShopModule(this RouteGroupBuilder api)
    {
        var publicApi = api.MapGroup("/public")
            .AllowAnonymous()
            .RequireRateLimiting(RateLimits.Public)
            .WithTags(PublicTag)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
        publicApi.MapPublicCatalogue();
        publicApi.MapPublicBranches();
        return api;
    }
}
