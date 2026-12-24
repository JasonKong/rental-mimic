using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Infrastructure.Errors;
using RentalMimic.Api.Infrastructure.Security;
using RentalMimic.Api.Modules.Branches;
using RentalMimic.Api.Modules.Catalogue;
using RentalMimic.Api.Modules.Customers;
using RentalMimic.Api.Modules.Orders;
using RentalMimic.Api.Modules.Payments;
using RentalMimic.Api.Modules.Pricing;

namespace RentalMimic.Api.Modules.Billing;

/// <summary>Tells a customer their invoice is ready (M16). The Shop module implements it, with its emails.</summary>
public interface IInvoiceNotices
{
    /// <summary>Queues the invoice email for the logins of the order's customer that can read it.</summary>
    Task InvoiceIssuedAsync(int customerId, string orderNumber, string invoiceNumber, Money total, CancellationToken ct);

    /// <summary>
    /// Queues the credit note email (M21). <paramref name="owedBack"/> is what the branch now owes
    /// the customer for the order; zero when it gives nothing back.
    /// </summary>
    Task CreditNoteIssuedAsync(
        int customerId, string orderNumber, string creditNoteNumber, Money total, string reason, Money owedBack, CancellationToken ct);

    /// <summary>Queues the debit note email (M22). <paramref name="owed"/> is what the customer now owes for the order.</summary>
    Task DebitNoteIssuedAsync(
        int customerId, string orderNumber, string debitNoteNumber, Money total, string reason, Money owed, CancellationToken ct);
}

/// <summary>
/// Closing an order (M16): the balance must be zero, or written off by someone who may. Then the
/// invoice is made in the same transaction, numbered from the region's counter.
/// </summary>
internal sealed class OrderSettlement(
    AppDbContext db,
    IAuthorizationService authorization,
    IHttpContextAccessor accessor,
    ICurrentUser currentUser,
    IInvoiceNotices notices,
    InvoiceIssuer issuer) : IOrderSettlement
{
    public async Task<IResult?> SettleAsync(Order order, OrderBranchInfo branch, string? writeOffReason, DateTimeOffset now, CancellationToken ct)
    {
        var figures = await SettlementViews.FiguresAsync(db, order, ct);
        var balance = figures.Balance;
        var user = accessor.HttpContext?.User ?? throw new InvalidOperationException("Closing an order runs in a request.");
        if (balance < 0m)
        {
            return Unsettled(balance, order, $"The branch owes the customer {Amounts.Format(-balance)}. Give it back first.");
        }

        if (balance == 0m && writeOffReason is not null)
        {
            return ApiProblem.Validation("writeOff", "Nothing is owed, so there is nothing to write off.");
        }

        if (balance > 0m)
        {
            if (writeOffReason is null)
            {
                return Unsettled(balance, order, $"The customer still owes {Amounts.Format(balance)}. Take the payment, or write it off.");
            }

            if (!await authorization.IsAllowedAsync(user, branch.Ref, Policies.ManageBranch))
            {
                return ApiProblem.Forbidden("Only a region manager or an admin can write off a balance.");
            }
        }

        var written = balance;
        var invoice = await issuer.IssueAsync(order, branch, figures, written, writeOffReason, now, ct);
        db.Invoices().Add(invoice);
        if (written > 0m)
        {
            order.Events.Add(OrderEndpoints.Event(
                OrderEventType.WrittenOff,
                order.Status,
                order.Status,
                now,
                currentUser.UserId ?? throw new InvalidOperationException("A close needs a signed-in user."),
                new(Amount: Money.Of(written, order.Currency), Reason: writeOffReason)));
        }

        await notices.InvoiceIssuedAsync(order.CustomerId, order.Number, invoice.Number, Money.Of(invoice.Total, order.Currency), ct);
        return null;
    }

    private static ProblemHttpResult Unsettled(decimal balance, Order order, string detail) =>
        TypedResults.Problem(
            title: "The order's balance is not settled.",
            detail: detail,
            statusCode: StatusCodes.Status409Conflict,
            extensions: new Dictionary<string, object?>
            {
                [ApiProblem.CodeKey] = ErrorCodes.Unsettled,
                ["balance"] = Money.Of(balance, order.Currency),
            });
}
