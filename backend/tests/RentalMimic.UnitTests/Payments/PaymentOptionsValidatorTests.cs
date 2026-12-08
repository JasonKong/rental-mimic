using Microsoft.Extensions.Hosting.Internal;
using RentalMimic.Api.Modules.Payments;

namespace RentalMimic.UnitTests.Payments;

/// <summary>The settings checked at start (M14): Stripe needs both its test-mode keys; the fake is refused in Production.</summary>
public sealed class PaymentOptionsValidatorTests
{
    [Fact]
    public void The_fake_is_fine_outside_production_and_refused_in_it()
    {
        var options = new PaymentOptions { Provider = PaymentProvider.Fake };

        Assert.True(Validate(options, "Development").Succeeded);
        Assert.True(Validate(options, "Demo").Succeeded);
        Assert.Contains("cannot be Fake in Production", Validate(options, "Production").FailureMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void Stripe_needs_a_test_mode_key_and_the_webhook_secret()
    {
        var good = Stripe("sk_test_abcdefghijkl", "whsec_abcdefghijkl");

        Assert.True(Validate(good, "Production").Succeeded);
        Assert.True(Validate(Stripe("rk_test_abcdefghijkl", "whsec_abcdefghijkl"), "Production").Succeeded);
        foreach (var (key, secret) in new[] { ("", "whsec_abcdefghijkl"), ("sk_live_abcdefghijkl", "whsec_abcdefghijkl"), ("pk_test_abcdefghijkl", "whsec_abcdefghijkl"), ("sk_test_abcdefghijkl", "") })
        {
            var result = Validate(Stripe(key, secret), "Production");

            Assert.True(result.Failed, $"{key} / {secret}");
            Assert.DoesNotContain("abcdefghijkl", result.FailureMessage, StringComparison.Ordinal);
        }
    }

    private static PaymentOptions Stripe(string key, string secret) => new()
    {
        Provider = PaymentProvider.Stripe,
        Stripe = new PaymentOptions.StripeSettings { SecretKey = key, WebhookSecret = secret },
    };

    private static Microsoft.Extensions.Options.ValidateOptionsResult Validate(PaymentOptions options, string environment) =>
        new PaymentOptionsValidator(new HostingEnvironment { EnvironmentName = environment }).Validate(null, options);
}
