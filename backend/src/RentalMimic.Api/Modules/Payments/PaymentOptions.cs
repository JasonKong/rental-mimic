using Microsoft.Extensions.Options;
using RentalMimic.Api.Infrastructure;

namespace RentalMimic.Api.Modules.Payments;

/// <summary>
/// The <c>Payments</c> settings (M14). <c>Provider</c> is <c>Fake</c> unless set; <c>Stripe</c>
/// needs Stripe's test keys from the environment, never from the repository.
/// </summary>
public sealed class PaymentOptions
{
    public const string SectionName = "Payments";

    public PaymentProvider Provider { get; set; } = PaymentProvider.Fake;

    public StripeSettings Stripe { get; set; } = new();

    public FakeSettings Fake { get; set; } = new();

    /// <summary>What the chosen provider's events are signed with.</summary>
    public string WebhookSecret() => Provider == PaymentProvider.Stripe ? Stripe.WebhookSecret : Fake.WebhookSecret;

    public sealed class StripeSettings
    {
        /// <summary>A test-mode secret or restricted key: <c>sk_test_…</c> or <c>rk_test_…</c>.</summary>
        public string SecretKey { get; set; } = string.Empty;

        /// <summary>The webhook endpoint's signing secret: <c>whsec_…</c>.</summary>
        public string WebhookSecret { get; set; } = string.Empty;
    }

    public sealed class FakeSettings
    {
        /// <summary>What the fake signs its events with. It guards nothing real, so it has a default.</summary>
        public string WebhookSecret { get; set; } = "whsec_fake_rental_mimic_development_only";
    }
}

/// <summary>
/// Checked at every start: Stripe needs both its keys, and they must be test-mode keys, since
/// M14 takes no real money; the fake is refused in Production.
/// </summary>
public sealed class PaymentOptionsValidator(IHostEnvironment environment) : IValidateOptions<PaymentOptions>
{
    public ValidateOptionsResult Validate(string? name, PaymentOptions options)
    {
        var failures = new List<string>();
        switch (options.Provider)
        {
            case PaymentProvider.Stripe:
                if (!IsTestKey(options.Stripe.SecretKey))
                {
                    failures.Add("Payments:Stripe:SecretKey must be a Stripe test-mode key (sk_test_ or rk_test_).");
                }

                if (!options.Stripe.WebhookSecret.StartsWith("whsec_", StringComparison.Ordinal))
                {
                    failures.Add("Payments:Stripe:WebhookSecret must be the webhook's signing secret (whsec_).");
                }

                break;
            case PaymentProvider.Fake:
                if (environment.IsProduction() && !AppEnvironments.IsWritingOpenApiDocument)
                {
                    failures.Add("Payments:Provider cannot be Fake in Production.");
                }

                if (options.Fake.WebhookSecret.Length < 16)
                {
                    failures.Add("Payments:Fake:WebhookSecret must have at least 16 characters.");
                }

                break;
            default:
                failures.Add("Payments:Provider must be Fake or Stripe.");
                break;
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }

    private static bool IsTestKey(string key) =>
        key.Length > 8 && (key.StartsWith("sk_test_", StringComparison.Ordinal) || key.StartsWith("rk_test_", StringComparison.Ordinal));
}
