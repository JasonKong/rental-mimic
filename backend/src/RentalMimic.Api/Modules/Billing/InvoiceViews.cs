using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Infrastructure.Errors;
using RentalMimic.Api.Modules.Branches;
using RentalMimic.Api.Modules.Orders;
using RentalMimic.Api.Modules.Pricing;

namespace RentalMimic.Api.Modules.Billing;

/// <summary>
/// A hire line as the invoice copied it, with its working. <c>Category</c> is the product's
/// category name when the invoice was made (M17); null on an invoice made before that.
/// </summary>
public sealed record InvoiceLine(
    string Sku,
    string Name,
    int Quantity,
    bool IsHalfDay,
    int ChargeableDays,
    IReadOnlyList<QuoteUnit> Working,
    Money RentalCharge,
    Money Gross,
    Money Discount,
    Money Net,
    IReadOnlyList<string> Units,
    string? Category = null);

/// <summary>A charge as the invoice copied it.</summary>
public sealed record InvoiceCharge(ChargeType Type, string Description, string? AssetTag, Money Net, Money Tax, Money Total);

/// <summary>
/// An invoice (M16). <c>issuedAt</c> is an instant at the branch's offset. <c>total</c> is the
/// hire and the charges with tax; what was paid by deposit and at the branch, and what was written
/// off, add up to it.
/// </summary>
public sealed record InvoiceResponse(
    string Number,
    string OrderNumber,
    DateTimeOffset IssuedAt,
    string CustomerCode,
    string CustomerName,
    string BranchCode,
    string BranchName,
    Currency Currency,
    decimal TaxRate,
    IReadOnlyList<InvoiceLine> Lines,
    IReadOnlyList<InvoiceCharge> Charges,
    Money Gross,
    Money Discount,
    Money Subtotal,
    Money HireTax,
    Money ChargesNet,
    Money ChargesTax,
    Money Total,
    Money DepositApplied,
    Money PaidAtBranch,
    Money RefundedAtBranch,
    Money WrittenOff,
    string? WriteOffReason);

/// <summary>Reads invoices.</summary>
public static class InvoiceViews
{
    internal static InvoiceResponse ToResponse(Invoice invoice, string timeZoneId)
    {
        Money M(decimal amount) => Money.Of(amount, invoice.Currency);
        return new InvoiceResponse(
            invoice.Number,
            invoice.OrderNumber,
            BranchTime.AtBranch(invoice.IssuedAt, timeZoneId),
            invoice.CustomerCode,
            invoice.CustomerName,
            invoice.BranchCode,
            invoice.BranchName,
            invoice.Currency,
            invoice.TaxRate,
            OrderJson.Read<List<InvoiceLine>>(invoice.Lines),
            OrderJson.Read<List<InvoiceCharge>>(invoice.ChargeLines),
            M(invoice.Gross),
            M(invoice.Discount),
            M(invoice.Subtotal),
            M(invoice.HireTax),
            M(invoice.ChargesNet),
            M(invoice.ChargesTax),
            M(invoice.Total),
            M(invoice.DepositApplied),
            M(invoice.PaidAtBranch),
            M(invoice.RefundedAtBranch),
            M(invoice.WrittenOff),
            invoice.WriteOffReason);
    }

    /// <summary>The invoice of an order, as the branch's clock shows it; null for an order with none.</summary>
    public static async Task<InvoiceResponse?> ForOrderAsync(AppDbContext db, int orderId, string timeZoneId, CancellationToken ct)
    {
        var invoice = await db.Invoices().AsNoTracking().SingleOrDefaultAsync(i => i.OrderId == orderId, ct);
        return invoice is null ? null : ToResponse(invoice, timeZoneId);
    }

    internal static ProblemHttpResult NotFound() => ApiProblem.NotFound("The invoice");
}
