using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Modules.Orders;
using RentalMimic.Api.Modules.Pricing;

namespace RentalMimic.Api.Modules.Payments;

/// <summary>
/// A deposit becoming paid or refunded (M14), with its event in the order's history. The events
/// are written as the login that placed the order: it is the customer's money. Their data says
/// what caused them. The caller saves.
/// </summary>
internal static class DepositChanges
{
    /// <summary>
    /// Records a pending deposit as paid; one already expired, because its order was cancelled, is
    /// recorded too, and then refunded. False when it was paid already, or is past being paid.
    /// </summary>
    public static async Task<bool> MarkPaidAsync(
        AppDbContext db, Payment payment, string? paymentIntentId, DateTimeOffset now, string reason, CancellationToken ct)
    {
        if (payment.Status is not (PaymentStatus.Pending or PaymentStatus.Expired))
        {
            return false;
        }

        payment.Status = PaymentStatus.Paid;
        payment.PaidAt = now;
        payment.PaymentIntentId = paymentIntentId ?? payment.PaymentIntentId;
        payment.CheckoutUrl = null;
        await AddEventAsync(db, payment, OrderEventType.DepositPaid, now, reason, ct);
        return true;
    }

    /// <summary>Records a paid deposit as refunded in full; false when there is nothing to refund.</summary>
    public static async Task<bool> MarkRefundedAsync(AppDbContext db, Payment payment, DateTimeOffset now, string reason, CancellationToken ct)
    {
        if (payment.Status is not (PaymentStatus.Paid or PaymentStatus.Refunding or PaymentStatus.RefundFailed))
        {
            return false;
        }

        payment.Status = PaymentStatus.Refunded;
        payment.RefundedAt = now;
        payment.NextRefundAt = null;
        payment.LastError = null;
        await AddEventAsync(db, payment, OrderEventType.DepositRefunded, now, reason, ct);
        return true;
    }

    private static async Task AddEventAsync(
        AppDbContext db, Payment payment, OrderEventType type, DateTimeOffset now, string reason, CancellationToken ct)
    {
        var order = await db.Set<Order>().SingleAsync(o => o.Id == payment.OrderId, ct);
        var by = payment.CreatedBy ?? order.CreatedBy
            ?? throw new InvalidOperationException($"Payment {payment.Id} has no login that placed its order.");
        order.Events.Add(OrderEndpoints.Event(
            type, order.Status, order.Status, now, by, new OrderEventData(Reason: reason, Deposit: Money.Of(payment.Amount, payment.Currency))));
    }
}
