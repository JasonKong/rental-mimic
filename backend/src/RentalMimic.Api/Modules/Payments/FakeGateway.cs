using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Options;
using RentalMimic.Api.Infrastructure.Email;

namespace RentalMimic.Api.Modules.Payments;

/// <summary>
/// The payment provider for development, CI, the end-to-end tests and a demo without Stripe's
/// keys (M14). Its checkout page is the storefront's <c>/fake-checkout/{session}</c>, which says it
/// is a test page; no money moves. It keeps its sessions in memory, so after the API restarts an
/// unpaid session is gone and its deposit is paid from a new one. A paid session's event is
/// written as Stripe writes it, for the webhook's own code to handle (see <see cref="CompletedEvent"/>).
/// </summary>
public sealed class FakeGateway(TimeProvider time, IOptions<EmailOptions> email) : IPaymentGateway
{
    public const string CheckoutPath = "/fake-checkout";

    public const string FakePaymentPrefix = "pi_fake_";

    private readonly ConcurrentDictionary<string, FakeSession> _sessions = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, RefundResult> _refunds = new(StringComparer.Ordinal);

    /// <summary>Tests set these to see what a provider that fails does to the app.</summary>
    public bool FailToCreate { get; set; }

    public bool FailToRefund { get; set; }

    public bool FailToExpire { get; set; }

    public PaymentProvider Provider => PaymentProvider.Fake;

    /// <summary>Puts the switches back, between tests.</summary>
    public void Reset()
    {
        FailToCreate = false;
        FailToRefund = false;
        FailToExpire = false;
    }

    public Task<CheckoutSession> CreateSessionAsync(CheckoutRequest request, CancellationToken ct)
    {
        if (FailToCreate)
        {
            throw new PaymentGatewayException("The fake provider was told to fail.");
        }

        var id = $"cs_fake_{Random(24)}";
        var session = new FakeSession(
            new CheckoutSession(
                id,
                email.Value.Link($"{CheckoutPath}/{id}", new Dictionary<string, string>()),
                CheckoutState.Open,
                false,
                request.Reference,
                request.Amount,
                request.Currency,
                null,
                request.ExpiresAt),
            request);
        _sessions[id] = session;
        return Task.FromResult(session.Session);
    }

    public Task<CheckoutSession?> GetSessionAsync(string sessionId, CancellationToken ct) =>
        Task.FromResult(Find(sessionId)?.Session);

    public Task<CheckoutSession?> ExpireSessionAsync(string sessionId, CancellationToken ct)
    {
        if (FailToExpire)
        {
            throw new PaymentGatewayException("The fake provider was told to fail.");
        }

        while (Find(sessionId) is { } found)
        {
            if (found.Session.State != CheckoutState.Open)
            {
                return Task.FromResult<CheckoutSession?>(found.Session);
            }

            var expired = found with { Session = found.Session with { State = CheckoutState.Expired, Url = null } };
            if (_sessions.TryUpdate(sessionId, expired, found))
            {
                return Task.FromResult<CheckoutSession?>(expired.Session);
            }
        }

        return Task.FromResult<CheckoutSession?>(null);
    }

    public Task<RefundResult> RefundAsync(string paymentIntentId, string idempotencyKey, CancellationToken ct, decimal? amount = null)
    {
        if (FailToRefund)
        {
            throw new PaymentGatewayException("The fake provider was told to fail.");
        }

        // A fake payment survives the API's restart, as its session does not, and the seed's has no session at all.
        if (!paymentIntentId.StartsWith(FakePaymentPrefix, StringComparison.Ordinal))
        {
            throw new PaymentGatewayException($"No such payment: {paymentIntentId}.");
        }

        return Task.FromResult(_refunds.GetOrAdd(idempotencyKey, _ => new RefundResult($"re_fake_{Random(24)}", "succeeded")));
    }

    /// <summary>The session with what it was made for, as the fake checkout page shows it; null when unknown.</summary>
    public FakeSession? Find(string sessionId)
    {
        if (!_sessions.TryGetValue(sessionId, out var found))
        {
            return null;
        }

        // A session past its time expires, as the provider's do.
        if (found.Session.State == CheckoutState.Open && time.GetUtcNow() >= found.Session.ExpiresAt)
        {
            var expired = found with { Session = found.Session with { State = CheckoutState.Expired, Url = null } };
            _sessions.TryUpdate(sessionId, expired, found);
            return _sessions.TryGetValue(sessionId, out var now) ? now : null;
        }

        return found;
    }

    /// <summary>Pays an open session, as the customer would on the provider's page; null when it cannot be paid.</summary>
    public FakeSession? Pay(string sessionId)
    {
        while (Find(sessionId) is { Session.State: CheckoutState.Open } found)
        {
            var paid = found with
            {
                Session = found.Session with { State = CheckoutState.Complete, Paid = true, PaymentIntentId = $"{FakePaymentPrefix}{Random(24)}", Url = null },
            };
            if (_sessions.TryUpdate(sessionId, paid, found))
            {
                return paid;
            }
        }

        return null;
    }

    /// <summary>
    /// The <c>checkout.session.completed</c> event of a paid session, as Stripe would send it, with
    /// only the fields the webhook reads.
    /// </summary>
    public byte[] CompletedEvent(FakeSession paid) => JsonSerializer.SerializeToUtf8Bytes(new
    {
        id = $"evt_fake_{Random(24)}",
        @object = "event",
        type = PaymentWebhooks.SessionCompleted,
        created = time.GetUtcNow().ToUnixTimeSeconds(),
        livemode = false,
        data = new
        {
            @object = new
            {
                id = paid.Session.Id,
                @object = "checkout.session",
                status = "complete",
                payment_status = paid.Session.Paid ? "paid" : "unpaid",
                amount_total = MinorUnits.From(paid.Session.Amount),
                currency = paid.Session.Currency.ToString().ToLowerInvariant(),
                client_reference_id = paid.Session.Reference,
                payment_intent = paid.Session.PaymentIntentId,
            },
        },
    });

    private static string Random(int length) => RandomNumberGenerator.GetHexString(length, lowercase: true);
}

/// <summary>A fake session and what it was made for.</summary>
public sealed record FakeSession(CheckoutSession Session, CheckoutRequest Request);
