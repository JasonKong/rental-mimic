using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Infrastructure.Email;
using RentalMimic.Api.Infrastructure.Errors;
using RentalMimic.Api.Modules.Branches;
using RentalMimic.Api.Modules.Orders;
using RentalMimic.Api.Modules.Pricing;

namespace RentalMimic.Api.Modules.Payments;

/// <summary>
/// An online order's deposit as its customer sees it (M14). The times are instants at the
/// branch's offset. <c>checkoutUrl</c> is where to pay it, while it can be paid;
/// <c>payAtBranch</c> is what is left of the total, paid at the branch at pickup.
/// </summary>
public sealed record DepositResponse(
    Money Amount,
    PaymentStatus Status,
    DateTimeOffset PayBy,
    DateTimeOffset? PaidAt,
    DateTimeOffset? RefundedAt,
    string? CheckoutUrl,
    Money PayAtBranch);

/// <summary>What the Shop module asks of the deposits: one for each online order it places, and the way to pay it.</summary>
public interface IDeposits
{
    /// <summary>Adds the deposit of a saved online order to the unit of work; null when the order takes none.</summary>
    Payment? Add(Order order, DateTimeOffset now);

    /// <summary>
    /// Makes the deposit's checkout session at the provider, once the order is saved, so no call
    /// to the provider runs while the order's rows are locked. A provider that fails leaves the
    /// deposit without a session: the customer pays it again from the order's page.
    /// </summary>
    Task OpenCheckoutAsync(int paymentId, string orderNumber, string customerEmail, CancellationToken ct);

    /// <summary>
    /// The deposit with a checkout URL, making a session when there is none or the last has
    /// expired; 409 <c>INVALID_TRANSITION</c> when it can no longer be paid, 404 when the order has
    /// none, 503 <c>PAYMENT_UNAVAILABLE</c> when the provider cannot be reached.
    /// </summary>
    Task<Results<Ok<DepositResponse>, ProblemHttpResult>> CheckoutAsync(
        int orderId, string orderNumber, string customerEmail, string timeZoneId, CancellationToken ct);
}

internal sealed partial class Deposits(
    AppDbContext db,
    IPaymentGateway gateway,
    IOptions<EmailOptions> site,
    TimeProvider time,
    ILogger<Deposits> logger) : IDeposits
{
    /// <summary>Stripe's shortest session is 30 minutes; a minute more keeps a slow request inside it.</summary>
    private static readonly TimeSpan ShortestSession = TimeSpan.FromMinutes(31);

    public Payment? Add(Order order, DateTimeOffset now)
    {
        if (order.Source != OrderSource.Online || order.Id == 0)
        {
            return null;
        }

        var amount = DepositRule.For(order.Total);
        if (amount == 0)
        {
            return null;
        }

        var payment = new Payment
        {
            OrderId = order.Id,
            Amount = amount,
            Currency = order.Currency,
            Status = PaymentStatus.Pending,
            Provider = gateway.Provider,
            PayBy = now + DepositRule.PayWithin,
        };
        db.Payments().Add(payment);
        return payment;
    }

    public async Task OpenCheckoutAsync(int paymentId, string orderNumber, string customerEmail, CancellationToken ct)
    {
        var payment = await db.Payments().SingleAsync(p => p.Id == paymentId, ct);
        try
        {
            await NewSessionAsync(payment, orderNumber, customerEmail, ct);
            await db.SaveChangesAsync(ct);
        }
        catch (PaymentGatewayException exception)
        {
            LogNoSession(exception, paymentId);
        }
    }

    public async Task<Results<Ok<DepositResponse>, ProblemHttpResult>> CheckoutAsync(
        int orderId, string orderNumber, string customerEmail, string timeZoneId, CancellationToken ct)
    {
        var found = await (
            from p in db.Payments()
            join o in db.Set<Order>() on p.OrderId equals o.Id
            where p.OrderId == orderId
            select new { Payment = p, o.Total }).SingleOrDefaultAsync(ct);
        if (found is null)
        {
            return ApiProblem.NotFound("The deposit");
        }

        var payment = found.Payment;
        var now = time.GetUtcNow();
        if (payment.Status != PaymentStatus.Pending || now >= payment.PayBy)
        {
            return ApiProblem.Conflict(
                ErrorCodes.InvalidTransition,
                "This deposit cannot be paid now.",
                payment.Status == PaymentStatus.Pending ? "The time to pay it has passed." : "It is not waiting to be paid.");
        }

        try
        {
            var session = payment.SessionId is { } id ? await gateway.GetSessionAsync(id, ct) : null;
            if (session is null or { State: CheckoutState.Expired })
            {
                await NewSessionAsync(payment, orderNumber, customerEmail, ct);
                await db.SaveChangesAsync(ct);
            }
            else if (session.State == CheckoutState.Complete)
            {
                // Paid already: the provider's event records it. There is nothing more to pay.
                return TypedResults.Ok(DepositViews.ToResponse(payment, found.Total, timeZoneId, now, payable: false));
            }
        }
        catch (PaymentGatewayException exception)
        {
            LogNoSession(exception, payment.Id);
            return ApiProblem.Create(
                StatusCodes.Status503ServiceUnavailable,
                ErrorCodes.PaymentUnavailable,
                "The payment provider cannot be reached.",
                "Nothing has changed. Try again in a few minutes.");
        }
        catch (DbUpdateConcurrencyException)
        {
            return ApiProblem.Conflict(ErrorCodes.Conflict, "The deposit changed at the same time. Try again.");
        }

        return TypedResults.Ok(DepositViews.ToResponse(payment, found.Total, timeZoneId, now));
    }

    private async Task NewSessionAsync(Payment payment, string orderNumber, string customerEmail, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var orderPath = $"/account/orders/{orderNumber}";
        var session = await gateway.CreateSessionAsync(
            new CheckoutRequest(
                payment.Id.ToString(System.Globalization.CultureInfo.InvariantCulture),
                payment.Amount,
                payment.Currency,
                $"Deposit for Mimic Hire booking {orderNumber}",
                customerEmail,
                site.Value.Link(orderPath, new Dictionary<string, string> { ["paid"] = "1" }),
                site.Value.Link(orderPath, new Dictionary<string, string>()),
                Max(payment.PayBy, now + ShortestSession)),
            ct);
        payment.SessionId = session.Id;
        payment.CheckoutUrl = session.Url;
    }

    private static DateTimeOffset Max(DateTimeOffset a, DateTimeOffset b) => a > b ? a : b;

    [LoggerMessage(Level = LogLevel.Warning, Message = "No checkout session for payment {PaymentId}; the customer can pay it again from the order's page.")]
    private partial void LogNoSession(Exception exception, int paymentId);
}

/// <summary>Deposits as the storefront shows them, read in the order answers' own queries.</summary>
public static class DepositViews
{
    /// <summary>The deposits of these orders, by order.</summary>
    public static Task<Dictionary<int, Payment>> ForOrdersAsync(AppDbContext db, IReadOnlyCollection<int> orderIds, CancellationToken ct) =>
        db.Payments().AsNoTracking().Where(p => orderIds.Contains(p.OrderId)).ToDictionaryAsync(p => p.OrderId, ct);

    /// <summary>The deposit; its checkout URL only while it is waiting to be paid, before its time, and <paramref name="payable"/>.</summary>
    public static DepositResponse ToResponse(Payment payment, decimal orderTotal, string timeZoneId, DateTimeOffset now, bool payable = true) =>
        new(
            Money.Of(payment.Amount, payment.Currency),
            payment.Status,
            BranchTime.AtBranch(payment.PayBy, timeZoneId),
            payment.PaidAt is { } paid ? BranchTime.AtBranch(paid, timeZoneId) : null,
            payment.RefundedAt is { } refunded ? BranchTime.AtBranch(refunded, timeZoneId) : null,
            payable && payment.Status == PaymentStatus.Pending && now < payment.PayBy ? payment.CheckoutUrl : null,
            Money.Of(orderTotal - payment.Amount, payment.Currency));
}
