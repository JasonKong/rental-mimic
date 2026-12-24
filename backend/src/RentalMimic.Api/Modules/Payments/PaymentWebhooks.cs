using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using RentalMimic.Api.Infrastructure.Data;

namespace RentalMimic.Api.Modules.Payments;

/// <summary>What became of a provider's event.</summary>
public enum WebhookOutcome
{
    /// <summary>It changed a deposit.</summary>
    Recorded,

    /// <summary>It was handled before; nothing changed.</summary>
    Repeated,

    /// <summary>Recorded as handled, and nothing to change: another type, or a deposit it does not fit.</summary>
    Ignored,

    /// <summary>The signature is missing, wrong or too old; nothing was read.</summary>
    BadSignature,

    /// <summary>Signed, but not an event this app can read.</summary>
    Malformed,
}

/// <summary>
/// The provider's events (M14), from Stripe's webhook or handed over by the fake provider: the
/// signature checked, each event handled once by its ID, in one transaction with what it changes.
/// </summary>
public interface IPaymentWebhooks
{
    Task<WebhookOutcome> HandleAsync(ReadOnlyMemory<byte> body, string? signature, CancellationToken ct);
}

internal sealed partial class PaymentWebhooks(
    AppDbContext db, IOptions<PaymentOptions> options, TimeProvider time, ILogger<PaymentWebhooks> logger) : IPaymentWebhooks
{
    public const string SessionCompleted = "checkout.session.completed";

    public const string ChargeRefunded = "charge.refunded";

    public async Task<WebhookOutcome> HandleAsync(ReadOnlyMemory<byte> body, string? signature, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        if (!StripeSignature.IsValid(body.Span, signature, options.Value.WebhookSecret(), now))
        {
            LogBadSignature();
            return WebhookOutcome.BadSignature;
        }

        if (ProviderEvent.Read(body) is not { } providerEvent)
        {
            LogMalformed();
            return WebhookOutcome.Malformed;
        }

        try
        {
            var outcome = await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                db.ChangeTracker.Clear();
                await using var transaction = await db.Database.BeginTransactionAsync(ct);
                if (await db.PaymentWebhookEvents().AnyAsync(e => e.EventId == providerEvent.Id, ct))
                {
                    return WebhookOutcome.Repeated;
                }

                db.PaymentWebhookEvents().Add(new PaymentWebhookEvent { EventId = providerEvent.Id, Type = providerEvent.Type, ReceivedAt = now });
                var handled = await HandleAsync(providerEvent, now, ct);
                await db.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
                return handled;
            });
            LogHandled(providerEvent.Id, providerEvent.Type, outcome);
            return outcome;
        }
        catch (DbUpdateException exception) when (DbErrors.IsUniqueViolation(exception, "PK_PaymentWebhookEvents"))
        {
            // The same event, delivered twice at once: the other delivery handled it.
            return WebhookOutcome.Repeated;
        }
    }

    private async Task<WebhookOutcome> HandleAsync(ProviderEvent providerEvent, DateTimeOffset now, CancellationToken ct)
    {
        if (providerEvent.Livemode)
        {
            // M14 takes no real money; a live event is someone else's.
            LogLiveEvent(providerEvent.Id);
            return WebhookOutcome.Ignored;
        }

        return providerEvent.Type switch
        {
            SessionCompleted => await SessionCompletedAsync(providerEvent, now, ct),
            ChargeRefunded => await ChargeRefundedAsync(providerEvent, now, ct),
            _ => WebhookOutcome.Ignored,
        };
    }

    /// <summary>A paid checkout session pays its deposit, when the amount and currency are the deposit's.</summary>
    private async Task<WebhookOutcome> SessionCompletedAsync(ProviderEvent completed, DateTimeOffset now, CancellationToken ct)
    {
        var payment = completed.ObjectId is { } sessionId
            ? await db.Payments().SingleOrDefaultAsync(p => p.SessionId == sessionId, ct)
            : null;
        if (payment is null)
        {
            LogUnknown(completed.Id, completed.Type);
            return WebhookOutcome.Ignored;
        }

        if (completed.PaymentStatus != "paid")
        {
            // Not paid yet: a later event says when it is.
            return WebhookOutcome.Ignored;
        }

        if (completed.Amount != MinorUnits.From(payment.Amount)
            || !string.Equals(completed.Currency, payment.Currency.ToString(), StringComparison.OrdinalIgnoreCase))
        {
            LogMismatch(completed.Id, payment.Id);
            return WebhookOutcome.Ignored;
        }

        return await DepositChanges.MarkPaidAsync(db, payment, completed.PaymentIntent, now, "The payment provider confirmed the payment.", ct)
            ? WebhookOutcome.Recorded
            : WebhookOutcome.Ignored;
    }

    /// <summary>A charge refunded in full confirms its deposit's refund; a part refund changes nothing.</summary>
    private async Task<WebhookOutcome> ChargeRefundedAsync(ProviderEvent refunded, DateTimeOffset now, CancellationToken ct)
    {
        var payment = refunded.PaymentIntent is { } intent
            ? await db.Payments().SingleOrDefaultAsync(p => p.PaymentIntentId == intent, ct)
            : null;
        if (payment is null)
        {
            LogUnknown(refunded.Id, refunded.Type);
            return WebhookOutcome.Ignored;
        }

        // Money given back by hand (M22) is already on the order as refunds, so even when it adds
        // up to the whole deposit, the deposit still counts as paid.
        if (!refunded.Refunded || payment.ReturnedToCard > 0m)
        {
            return WebhookOutcome.Ignored;
        }

        return await DepositChanges.MarkRefundedAsync(db, payment, now, "The payment provider confirmed the refund.", ct)
            ? WebhookOutcome.Recorded
            : WebhookOutcome.Ignored;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "A payment webhook was refused: its signature is missing, wrong or too old.")]
    private partial void LogBadSignature();

    [LoggerMessage(Level = LogLevel.Warning, Message = "A signed payment webhook could not be read as an event.")]
    private partial void LogMalformed();

    [LoggerMessage(Level = LogLevel.Information, Message = "Payment event {EventId} ({Type}): {Outcome}.")]
    private partial void LogHandled(string eventId, string type, WebhookOutcome outcome);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Payment event {EventId} is from live mode and was left alone.")]
    private partial void LogLiveEvent(string eventId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Payment event {EventId} ({Type}) names no payment of this app.")]
    private partial void LogUnknown(string eventId, string type);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Payment event {EventId} does not match the amount or currency of payment {PaymentId}; it was left alone.")]
    private partial void LogMismatch(string eventId, int paymentId);
}

/// <summary>
/// The parts of a provider's event this app reads: the event's ID and type, and from its object
/// (a checkout session or a charge) the object's ID, payment status, amount, currency, payment ID
/// and whether it is refunded in full.
/// </summary>
internal sealed record ProviderEvent(
    string Id,
    string Type,
    bool Livemode,
    string? ObjectId,
    string? PaymentStatus,
    long? Amount,
    string? Currency,
    string? PaymentIntent,
    bool Refunded)
{
    /// <summary>The event, or null when the body is not one.</summary>
    public static ProviderEvent? Read(ReadOnlyMemory<byte> body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || Text(root, "id") is not { Length: > 0 and <= PaymentWebhookEventConfiguration.MaxEventIdLength } id
                || Text(root, "type") is not { Length: > 0 and <= PaymentWebhookEventConfiguration.MaxTypeLength } type
                || !root.TryGetProperty("data", out var data)
                || data.ValueKind != JsonValueKind.Object
                || !data.TryGetProperty("object", out var item)
                || item.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            return new ProviderEvent(
                id,
                type,
                root.TryGetProperty("livemode", out var live) && live.ValueKind == JsonValueKind.True,
                Text(item, "id"),
                Text(item, "payment_status"),
                Number(item, "amount_total") ?? Number(item, "amount_refunded"),
                Text(item, "currency"),
                Text(item, "payment_intent"),
                item.TryGetProperty("refunded", out var refunded) && refunded.ValueKind == JsonValueKind.True);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static long? Number(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number)
            ? number
            : null;
}
