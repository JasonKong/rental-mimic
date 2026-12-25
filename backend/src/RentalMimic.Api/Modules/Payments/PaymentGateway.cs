using RentalMimic.Api.Modules.Branches;

namespace RentalMimic.Api.Modules.Payments;

/// <summary>A hosted checkout page to make for a deposit: what, how much, for whom, and where to go after.</summary>
/// <param name="Reference">The payment's own ID, which the provider gives back with the session.</param>
public sealed record CheckoutRequest(
    string Reference,
    decimal Amount,
    Currency Currency,
    string Description,
    string CustomerEmail,
    string SuccessUrl,
    string CancelUrl,
    DateTimeOffset ExpiresAt);

/// <summary>Where a checkout session stands at the provider.</summary>
public enum CheckoutState
{
    Open,
    Complete,
    Expired,
}

/// <summary>A checkout session as the provider knows it.</summary>
/// <param name="Paid">Whether the provider has the money: a complete session can still be waiting for it.</param>
public sealed record CheckoutSession(
    string Id,
    string? Url,
    CheckoutState State,
    bool Paid,
    string? Reference,
    decimal Amount,
    Currency Currency,
    string? PaymentIntentId,
    DateTimeOffset ExpiresAt);

/// <summary>A refund the provider accepted.</summary>
public sealed record RefundResult(string Id, string Status);

/// <summary>The provider could not do what was asked; the message says why, without any key.</summary>
public sealed class PaymentGatewayException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// The payment provider, behind one interface (M14): Stripe in test mode, or the fake that
/// development, CI and the end-to-end tests use. Card numbers never pass through it: the
/// customer pays on the provider's own page.
/// </summary>
public interface IPaymentGateway
{
    PaymentProvider Provider { get; }

    Task<CheckoutSession> CreateSessionAsync(CheckoutRequest request, CancellationToken ct);

    /// <summary>The session, or null when the provider has no such session.</summary>
    Task<CheckoutSession?> GetSessionAsync(string sessionId, CancellationToken ct);

    /// <summary>Closes an open session so it can no longer be paid, and answers it as it is then.</summary>
    Task<CheckoutSession?> ExpireSessionAsync(string sessionId, CancellationToken ct);

    /// <summary>Refunds a payment, in full when no amount is given (M22); the same key refunds once.</summary>
    Task<RefundResult> RefundAsync(string paymentIntentId, string idempotencyKey, CancellationToken ct, decimal? amount = null);
}

/// <summary>Amounts as providers count them: in cents.</summary>
public static class MinorUnits
{
    public static long From(decimal amount) => decimal.ToInt64(decimal.Round(amount * 100m, 0, MidpointRounding.AwayFromZero));

    public static decimal To(long minor) => minor / 100m;
}
