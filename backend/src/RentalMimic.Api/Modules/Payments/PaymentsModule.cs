using Microsoft.Extensions.Options;

namespace RentalMimic.Api.Modules.Payments;

/// <summary>
/// Online orders' deposits (M14): the payment provider behind <see cref="IPaymentGateway"/>,
/// chosen by <c>Payments:Provider</c> and checked at start, and the deposits the Shop module asks
/// for. It calls the Orders module and nothing calls it but the Shop module.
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
        return services;
    }
}
