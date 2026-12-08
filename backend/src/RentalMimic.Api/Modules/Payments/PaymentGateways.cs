using Microsoft.Extensions.Options;

namespace RentalMimic.Api.Modules.Payments;

/// <summary>
/// The provider that took a payment, for the deposit job to close its session or refund it
/// (M14). A fake payment, such as the seed's, stays with the fake after the app moves to Stripe;
/// a Stripe payment needs Stripe's keys.
/// </summary>
public sealed class PaymentGateways(IServiceProvider services, IOptions<PaymentOptions> options)
{
    public IPaymentGateway For(PaymentProvider provider) => provider switch
    {
        PaymentProvider.Fake => services.GetRequiredService<FakeGateway>(),
        PaymentProvider.Stripe when options.Value.Provider == PaymentProvider.Stripe => services.GetRequiredService<StripeGateway>(),
        _ => throw new PaymentGatewayException($"The {provider} provider is not set up."),
    };
}
