using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Modules.Branches;
using RentalMimic.Api.Modules.Catalogue;
using RentalMimic.Api.Modules.Orders;
using RentalMimic.Api.Modules.Payments;
using RentalMimic.Api.Modules.Pricing;

namespace RentalMimic.Api.Modules.Billing;

/// <summary>A charge on an order. The time is an instant at the branch's offset.</summary>
public sealed record SettlementCharge(
    int Id, ChargeType Type, string Description, string? AssetTag, Money Net, Money Tax, Money Total, DateTimeOffset At);

/// <summary>A payment taken at the branch or a refund given there, by whom and when (an instant at the branch's offset).</summary>
public sealed record SettlementPayment(
    int Id, PaymentKind Kind, PaymentMethod Method, Money Amount, string? Reference, DateTimeOffset At, string TakenBy);

/// <summary>
/// An online order's deposit, as far as the balance goes: it counts only while it is <c>Paid</c>.
/// <c>returnedToCard</c> is what has gone back to the card since (M22), and <c>returnable</c> what
/// this user can return now.
/// </summary>
public sealed record SettlementDeposit(Money Amount, PaymentStatus Status, Money ReturnedToCard, Money Returnable);

/// <summary>
/// What an order's money stands at (M16): the hire's total, its charges, the deposit, what was
/// taken and given back at the branch, and the balance (positive: the customer owes it; negative:
/// the branch owes it). <c>version</c> is the order's, for the <c>If-Match</c> of the next change.
/// </summary>
public sealed record SettlementResponse(
    int OrderId,
    string OrderNumber,
    OrderStatus Status,
    Money OrderTotal,
    IReadOnlyList<SettlementCharge> Charges,
    Money ChargesTotal,
    SettlementDeposit? Deposit,
    IReadOnlyList<SettlementPayment> Payments,
    Money Taken,
    Money GivenBack,
    Money Balance,
    Money Credited,
    Money WrittenOff,
    Money Debited,
    string? InvoiceNumber,
    bool CanWriteOff,
    string Version);

/// <summary>An order's money as stored, and its balance.</summary>
internal sealed record SettlementFigures(
    IReadOnlyList<(OrderCharge Charge, string? Tag)> Charges,
    Payment? Deposit,
    IReadOnlyList<(OrderPayment Payment, string TakenBy)> Payments,
    decimal Taken,
    decimal GivenBack,
    decimal Balance,
    decimal Credited,
    decimal WrittenOff,
    decimal Debited,
    string? InvoiceNumber);

/// <summary>Reads an order's settlement.</summary>
internal static class SettlementViews
{
    public static async Task<SettlementFigures> FiguresAsync(AppDbContext db, Order order, CancellationToken ct)
    {
        var charges = await (
            from c in db.OrderCharges().AsNoTracking()
            join a in db.Assets().AsNoTracking() on c.AssetId equals a.Id into units
            from unit in units.DefaultIfEmpty()
            where c.OrderId == order.Id
            orderby c.Id
            select new { Charge = c, Tag = unit.AssetTag }).ToListAsync(ct);
        var payments = await (
            from p in db.OrderPayments().AsNoTracking()
            join u in db.Users on p.TakenBy equals u.Id
            where p.OrderId == order.Id
            orderby p.Id
            select new { Payment = p, u.DisplayName }).ToListAsync(ct);
        var deposit = await db.Payments().AsNoTracking().Where(p => p.OrderId == order.Id).SingleOrDefaultAsync(ct);

        var taken = payments.Where(p => p.Payment.Kind == PaymentKind.Payment).Sum(p => p.Payment.Amount);
        var givenBack = payments.Where(p => p.Payment.Kind == PaymentKind.Refund).Sum(p => p.Payment.Amount);
        var invoice = await db.Invoices().AsNoTracking().Where(i => i.OrderId == order.Id)
            .Select(i => new { i.Id, i.Number, i.WrittenOff }).SingleOrDefaultAsync(ct);
        var credited = invoice is null ? 0m : await CreditNoteViews.Standing(db, invoice.Id).SumAsync(n => n.Total, ct);
        var debited = invoice is null
            ? 0m
            : await db.DebitNotes().AsNoTracking()
                .Where(n => n.InvoiceId == invoice.Id && n.ReversesCreditNoteId == null).SumAsync(n => n.Total, ct);
        var net = SettlementCalculator.Balance(new SettlementInput(
            order.Total,
            [.. charges.Select(c => c.Charge.Total)],
            deposit is { Status: PaymentStatus.Paid } ? deposit.Amount : 0m,
            taken,
            givenBack,
            credited,
            debited));
        var writtenOff = order.Status == OrderStatus.Closed && invoice is not null
            ? SettlementCalculator.WrittenOff(invoice.WrittenOff, credited)
            : 0m;
        return new SettlementFigures(
            [.. charges.Select(c => (c.Charge, c.Tag))],
            deposit,
            [.. payments.Select(p => (p.Payment, p.DisplayName))],
            taken,
            givenBack,
            net - writtenOff,
            credited,
            writtenOff,
            debited,
            invoice?.Number);
    }

    /// <summary>What can go back to the card: what the branch owes, up to what is left of a paid deposit.</summary>
    public static decimal Returnable(decimal balance, Payment? deposit) =>
        deposit is { Status: PaymentStatus.Paid, PaymentIntentId: not null }
            ? Math.Min(SettlementCalculator.MaxRefund(balance), deposit.Amount - deposit.ReturnedToCard)
            : 0m;

    public static async Task<SettlementResponse> BuildAsync(AppDbContext db, Order order, OrderBranchInfo branch, bool canWriteOff, CancellationToken ct)
    {
        var figures = await FiguresAsync(db, order, ct);
        var currency = order.Currency;
        Money M(decimal amount) => Money.Of(amount, currency);

        return new SettlementResponse(
            order.Id,
            order.Number,
            order.Status,
            M(order.Total),
            [.. figures.Charges.Select(c => new SettlementCharge(
                c.Charge.Id,
                c.Charge.Type,
                c.Charge.Description,
                c.Tag,
                M(c.Charge.Net),
                M(c.Charge.Tax),
                M(c.Charge.Total),
                BranchTime.AtBranch(c.Charge.CreatedAt, branch.TimeZoneId)))],
            M(figures.Charges.Sum(c => c.Charge.Total)),
            figures.Deposit is null
                ? null
                : new SettlementDeposit(
                    M(figures.Deposit.Amount),
                    figures.Deposit.Status,
                    M(figures.Deposit.ReturnedToCard),
                    M(canWriteOff ? Returnable(figures.Balance, figures.Deposit) : 0m)),
            [.. figures.Payments.Select(p => new SettlementPayment(
                p.Payment.Id,
                p.Payment.Kind,
                p.Payment.Method,
                M(p.Payment.Amount),
                p.Payment.Reference,
                BranchTime.AtBranch(p.Payment.At, branch.TimeZoneId),
                p.TakenBy))],
            M(figures.Taken),
            M(figures.GivenBack),
            M(figures.Balance),
            M(figures.Credited),
            M(figures.WrittenOff),
            M(figures.Debited),
            figures.InvoiceNumber,
            canWriteOff && order.Status == OrderStatus.Returned && figures.Balance > 0m,
            Convert.ToBase64String(order.RowVersion));
    }
}
