using Microsoft.Extensions.Options;
using RentalMimic.Api.Modules.Branches;
using Stripe;
using Stripe.Checkout;

namespace RentalMimic.Api.Modules.Payments;

/// <summary>
/// Stripe in its test mode (M14), through Stripe's .NET library: a hosted Checkout Session for
/// each deposit, read, expired and refunded. The key comes from <c>Payments:Stripe:SecretKey</c>,
/// which only the environment holds; CI never sets it, and no test calls Stripe.
/// </summary>
public sealed class StripeGateway(HttpClient http, IOptions<PaymentOptions> options) : IPaymentGateway
{
    private readonly StripeClient _client = new(
        options.Value.Stripe.SecretKey,
        httpClient: new SystemNetHttpClient(http, maxNetworkRetries: 2, enableTelemetry: false));

    public PaymentProvider Provider => PaymentProvider.Stripe;

    public async Task<CheckoutSession> CreateSessionAsync(CheckoutRequest request, CancellationToken ct)
    {
        var create = new SessionCreateOptions
        {
            Mode = "payment",
            ClientReferenceId = request.Reference,
            CustomerEmail = request.CustomerEmail,
            SuccessUrl = request.SuccessUrl,
            CancelUrl = request.CancelUrl,
            ExpiresAt = request.ExpiresAt.UtcDateTime,
            LineItems =
            [
                new SessionLineItemOptions
                {
                    Quantity = 1,
                    PriceData = new SessionLineItemPriceDataOptions
                    {
                        Currency = request.Currency.ToString().ToLowerInvariant(),
                        UnitAmount = MinorUnits.From(request.Amount),
                        ProductData = new SessionLineItemPriceDataProductDataOptions { Name = request.Description },
                    },
                },
            ],
            Metadata = new Dictionary<string, string> { ["payment"] = request.Reference },
        };
        return ToSession(await CallAsync(() => new SessionService(_client).CreateAsync(create, cancellationToken: ct)));
    }

    public async Task<CheckoutSession?> GetSessionAsync(string sessionId, CancellationToken ct)
    {
        try
        {
            return ToSession(await new SessionService(_client).GetAsync(sessionId, cancellationToken: ct));
        }
        catch (StripeException exception) when (exception.StripeError?.Code == "resource_missing")
        {
            return null;
        }
        catch (StripeException exception)
        {
            throw Failed(exception);
        }
    }

    public async Task<CheckoutSession?> ExpireSessionAsync(string sessionId, CancellationToken ct)
    {
        try
        {
            return ToSession(await new SessionService(_client).ExpireAsync(sessionId, cancellationToken: ct));
        }
        catch (StripeException exception) when (exception.StripeError?.Code == "resource_missing")
        {
            return null;
        }
        catch (StripeException exception) when (exception.HttpStatusCode == System.Net.HttpStatusCode.BadRequest)
        {
            // Only an open session can be expired: one already complete or expired is answered as it is.
            return await GetSessionAsync(sessionId, ct);
        }
        catch (StripeException exception)
        {
            throw Failed(exception);
        }
    }

    public async Task<RefundResult> RefundAsync(string paymentIntentId, string idempotencyKey, CancellationToken ct, decimal? amount = null)
    {
        var refund = await CallAsync(() => new RefundService(_client).CreateAsync(
            new RefundCreateOptions { PaymentIntent = paymentIntentId, Amount = amount is { } part ? MinorUnits.From(part) : null },
            new RequestOptions { IdempotencyKey = idempotencyKey },
            ct));
        return new RefundResult(refund.Id, refund.Status);
    }

    private static async Task<T> CallAsync<T>(Func<Task<T>> call)
    {
        try
        {
            return await call();
        }
        catch (StripeException exception)
        {
            throw Failed(exception);
        }
    }

    private static PaymentGatewayException Failed(StripeException exception) =>
        new($"Stripe answered {(int)exception.HttpStatusCode}: {exception.StripeError?.Code ?? "no code"}. {exception.StripeError?.Message}".Trim(), exception);

    private static CheckoutSession ToSession(Session session) => new(
        session.Id,
        session.Url,
        session.Status switch
        {
            "complete" => CheckoutState.Complete,
            "expired" => CheckoutState.Expired,
            _ => CheckoutState.Open,
        },
        session.PaymentStatus == "paid",
        session.ClientReferenceId,
        MinorUnits.To(session.AmountTotal ?? 0),
        Enum.TryParse<Currency>(session.Currency, ignoreCase: true, out var currency) ? currency : default,
        session.PaymentIntentId,
        new DateTimeOffset(DateTime.SpecifyKind(session.ExpiresAt, DateTimeKind.Utc)));
}
