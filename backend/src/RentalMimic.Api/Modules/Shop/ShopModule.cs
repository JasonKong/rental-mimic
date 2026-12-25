using RentalMimic.Api.Infrastructure.Sms;
using Microsoft.EntityFrameworkCore.Diagnostics;
using RentalMimic.Api.Infrastructure.Security;
using RentalMimic.Api.Modules.Billing;
using RentalMimic.Api.Modules.Orders;
using RentalMimic.Api.Modules.Payments;

namespace RentalMimic.Api.Modules.Shop;

/// <summary>
/// What the storefront reads and, from M12, what customers do there. The anonymous reads sit under
/// <c>/api/public</c>; they read the Catalogue and Branches modules, and from M13 availability and
/// list prices, and never write to them.
/// Customers' accounts sit under <c>/api/shop</c>, with their own cookie (see <see cref="ShopSession"/>).
/// </summary>
public static class ShopModule
{
    public const string PublicTag = "Public";

    /// <summary>The customers' endpoints (M12), which only the storefront's client includes.</summary>
    public const string ShopTag = "Shop";

    /// <summary>
    /// The storefront notices (M11): the outbox's interceptor, its sender, and the service that runs
    /// it; the customers' emails, including what the deposit job did (M14).
    /// </summary>
    public static IServiceCollection AddShopModule(this IServiceCollection services)
    {
        services.AddOptions<StorefrontNoticeOptions>()
            .BindConfiguration(StorefrontNoticeOptions.SectionName)
            .Validate(
                options => options.IsValid(),
                "Storefront:RevalidateUrl must be an http or https URL, with a Storefront:RevalidateSecret of at least 32 characters.")
            .ValidateOnStart();
        services.AddSingleton<StorefrontNoticeInterceptor>();
        services.AddSingleton<IInterceptor>(provider => provider.GetRequiredService<StorefrontNoticeInterceptor>());
        services.AddScoped<StorefrontNoticeSender>();
        services.AddScoped<ShopEmails>();
        services.AddScoped<IDepositNotices, ShopDepositNotices>();
        services.AddScoped<IReminderNotices, ShopReminderNotices>();
        services.AddScoped<SmsOutbox>();
        services.AddScoped<SmsDelivery>();
        services.AddSingleton<ISmsSender, FakeSmsSender>();
        services.AddScoped<IInvoiceNotices, ShopInvoiceNotices>();
        services.AddScoped<ShopCarts>();
        services.AddHostedService<UnconfirmedLoginService>();
        services.AddOptions<CartLimitOptions>().BindConfiguration(CartLimitOptions.SectionName);
        services.AddSingleton<CartLimiter>();
        services.AddHostedService<CartCleanupService>();
        services.AddHostedService<StorefrontNoticeService>();
        services.AddHttpClient(StorefrontNoticeSender.HttpClientName, client => client.Timeout = TimeSpan.FromSeconds(10));
        return services;
    }

    /// <summary>
    /// The anonymous, read-only endpoints under <c>/api/public</c>, with the public rate limit, and
    /// the customers' endpoints under <c>/api/shop</c>.
    /// </summary>
    public static RouteGroupBuilder MapShopModule(this RouteGroupBuilder api)
    {
        var publicApi = api.MapGroup("/public")
            .AllowAnonymous()
            .RequireRateLimiting(RateLimits.Public)
            .WithTags(PublicTag)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
        publicApi.MapPublicCatalogue();
        publicApi.MapPublicBranches();
        publicApi.MapPublicAvailability();
        publicApi.MapPublicRates();
        publicApi.MapPublicAlternatives();

        var shop = api.MapGroup("/shop").WithTags(ShopTag);
        shop.MapShopAccount().MapShopCart().MapShopOrders().MapShopRates();

        // The fake payment provider's checkout (M14), for its test page on the storefront.
        shop.MapGroup("/fake-checkout")
            .RequireAuthorization(ShopSession.Policy)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .MapFakeCheckout();
        return api;
    }
}
