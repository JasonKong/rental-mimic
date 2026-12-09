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

/// <summary>An online order's deposit, as far as the balance goes: it counts only while it is <c>Paid</c>.</summary>
public sealed record SettlementDeposit(Money Amount, PaymentStatus Status);

/// <summary>
/// What an order's money stands at (M16): the hire's total, its charges, the deposit and the
/// balance. <c>version</c> is the order's, for the <c>If-Match</c> of the next change.
/// </summary>
public sealed record SettlementResponse(
    int OrderId,
    string OrderNumber,
    OrderStatus Status,
    Money OrderTotal,
    IReadOnlyList<SettlementCharge> Charges,
    Money ChargesTotal,
    SettlementDeposit? Deposit,
    Money Balance,
    string Version);

/// <summary>Reads an order's settlement.</summary>
internal static class SettlementViews
{
    public static async Task<SettlementResponse> BuildAsync(AppDbContext db, Order order, OrderBranchInfo branch, CancellationToken ct)
    {
        var currency = order.Currency;
        Money M(decimal amount) => Money.Of(amount, currency);

        var charges = await (
            from c in db.OrderCharges().AsNoTracking()
            join a in db.Assets().AsNoTracking() on c.AssetId equals a.Id into units
            from unit in units.DefaultIfEmpty()
            where c.OrderId == order.Id
            orderby c.Id
            select new { Charge = c, Tag = unit.AssetTag }).ToListAsync(ct);
        var deposit = await db.Payments().AsNoTracking().Where(p => p.OrderId == order.Id).SingleOrDefaultAsync(ct);

        var chargesTotal = charges.Sum(c => c.Charge.Total);
        var balance = SettlementCalculator.Balance(new SettlementInput(
            order.Total,
            [.. charges.Select(c => c.Charge.Total)],
            deposit is { Status: PaymentStatus.Paid } ? deposit.Amount : 0m,
            0m,
            0m));
        return new SettlementResponse(
            order.Id,
            order.Number,
            order.Status,
            M(order.Total),
            [.. charges.Select(c => new SettlementCharge(
                c.Charge.Id,
                c.Charge.Type,
                c.Charge.Description,
                c.Tag,
                M(c.Charge.Net),
                M(c.Charge.Tax),
                M(c.Charge.Total),
                BranchTime.AtBranch(c.Charge.CreatedAt, branch.TimeZoneId)))],
            M(chargesTotal),
            deposit is null ? null : new SettlementDeposit(M(deposit.Amount), deposit.Status),
            M(balance),
            Convert.ToBase64String(order.RowVersion));
    }
}
