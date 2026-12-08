using Microsoft.Extensions.Options;

namespace RentalMimic.Api.Modules.Payments;

/// <summary>
/// Online orders' deposits (M14): the payment provider behind <see cref="IPaymentGateway"/>,
/// chosen by <c>Payments:Provider</c> and checked at start, and the deposits the Shop module asks
/// for, the provider's webhook, the job that cancels unpaid orders and refunds, and staff's view of
/// a deposit. It calls the Orders module and nothing calls it but the Shop module, which also tells
/// customers what the job did (<see cref="IDepositNotices"/>).
/// </summary>
public static class PaymentsModule
{
    public static IServiceCollection AddPaymentsModule(this IServiceCollection services)
    {
        services.AddOptions<PaymentOptions>().BindConfiguration(PaymentOptions.SectionName).ValidateOnStart();
        services.AddSingleton<IValidateOptions<PaymentOptions>, PaymentOptionsValidator>();
        services.AddSingleton<FakeGateway>();
        services.AddHttpClient<StripeGateway>(client => client.Timeout = TimeSpan.FromSeconds(30));
        services.AddScoped<IPaymentGateway>(provider =>
            provider.GetRequiredService<IOptions<PaymentOptions>>().Value.Provider == PaymentProvider.Stripe
                ? provider.GetRequiredService<StripeGateway>()
                : provider.GetRequiredService<FakeGateway>());
        services.AddScoped<IDeposits, Deposits>();
        services.AddScoped<IPaymentWebhooks, PaymentWebhooks>();
        services.AddScoped<PaymentGateways>();
        services.AddSingleton<DepositJob>();
        services.AddHostedService<DepositJobService>();
        return services;
    }

    /// <summary>
    /// The provider's webhook, <c>POST /api/hooks/stripe</c>: anonymous, since the provider signs
    /// its events instead, and outside the public rate limit. It is not in the OpenAPI document:
    /// no client of this app calls it.
    /// </summary>
    public static RouteGroupBuilder MapPaymentsModule(this RouteGroupBuilder api)
    {
        api.MapGroup("/hooks").AllowAnonymous().ExcludeFromDescription().MapPaymentWebhooks();
        return api.MapOrderDeposits();
    }
}
