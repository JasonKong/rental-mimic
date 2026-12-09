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
    IInvoiceNotices notices) : IOrderSettlement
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
        var invoice = await NewInvoiceAsync(order, branch, figures, written, writeOffReason, now, ct);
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

    private async Task<Invoice> NewInvoiceAsync(
        Order order, OrderBranchInfo branch, SettlementFigures figures, decimal writtenOff, string? reason, DateTimeOffset now, CancellationToken ct)
    {
        var region = await db.Set<Region>().AsNoTracking().Where(r => r.Id == branch.RegionId).Select(r => r.Code).SingleAsync(ct);
        var customer = await db.Set<Customer>().AsNoTracking().Where(c => c.Id == order.CustomerId)
            .Select(c => new { c.Code, c.Name }).SingleAsync(ct);
        var number = InvoiceNumber.For(region, await NextNumberAsync(branch.RegionId, ct));
        var response = await OrderViews.ToResponseAsync(db, order, branch, now, ct);
        var lines = response.Lines.Select(l => new InvoiceLine(
            l.Sku, l.ProductName, l.Quantity, l.IsHalfDay, l.ChargeableDays, l.Units, l.RentalCharge, l.Gross, l.Discount, l.Net,
            [.. l.Assets.Select(a => a.AssetTag)])).ToList();
        var charges = figures.Charges.Select(c => new InvoiceCharge(
            c.Charge.Type,
            c.Charge.Description,
            c.Tag,
            Money.Of(c.Charge.Net, order.Currency),
            Money.Of(c.Charge.Tax, order.Currency),
            Money.Of(c.Charge.Total, order.Currency))).ToList();
        var chargesTotal = figures.Charges.Sum(c => c.Charge.Total);
        return new Invoice
        {
            OrderId = order.Id,
            Number = number,
            IssuedAt = now,
            Currency = order.Currency,
            TaxRate = order.TaxRate,
            OrderNumber = order.Number,
            CustomerCode = customer.Code,
            CustomerName = customer.Name,
            BranchCode = branch.Code,
            BranchName = branch.Name,
            Lines = OrderJson.Write(lines),
            ChargeLines = OrderJson.Write(charges),
            Gross = order.Gross,
            Discount = order.Discount,
            Subtotal = order.Subtotal,
            HireTax = order.Tax,
            ChargesNet = figures.Charges.Sum(c => c.Charge.Net),
            ChargesTax = figures.Charges.Sum(c => c.Charge.Tax),
            Total = order.Total + chargesTotal,
            DepositApplied = figures.Deposit is { Status: PaymentStatus.Paid } deposit ? deposit.Amount : 0m,
            PaidAtBranch = figures.Taken,
            RefundedAtBranch = figures.GivenBack,
            WrittenOff = writtenOff,
            WriteOffReason = writtenOff > 0m ? reason : null,
        };
    }

    /// <summary>
    /// The region's next invoice number. The statement holds the region's counter row until the
    /// transaction ends, so two closes in one region queue and a close that fails uses no number.
    /// The query is not composed: SQL Server refuses <c>MERGE</c> inside a subquery.
    /// </summary>
    private async Task<int> NextNumberAsync(int regionId, CancellationToken ct) =>
        (await db.Database.SqlQuery<int>($"""
            MERGE [InvoiceCounters] WITH (HOLDLOCK) AS counter
            USING (SELECT {regionId} AS [RegionId]) AS wanted ON counter.[RegionId] = wanted.[RegionId]
            WHEN MATCHED THEN UPDATE SET counter.[Last] = counter.[Last] + 1
            WHEN NOT MATCHED THEN INSERT ([RegionId], [Last]) VALUES (wanted.[RegionId], 1)
            OUTPUT inserted.[Last] AS [Value];
            """).ToListAsync(ct)).Single();
}
