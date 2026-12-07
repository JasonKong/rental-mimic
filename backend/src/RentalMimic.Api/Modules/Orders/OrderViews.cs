using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Infrastructure.Http;
using RentalMimic.Api.Infrastructure.Security;
using RentalMimic.Api.Modules.Branches;
using RentalMimic.Api.Modules.Catalogue;
using RentalMimic.Api.Modules.Customers;
using RentalMimic.Api.Modules.Pricing;

namespace RentalMimic.Api.Modules.Orders;

/// <summary>An order's branch, as order rules and responses need it.</summary>
internal sealed record OrderBranchInfo(int Id, int RegionId, string Code, string Name, string TimeZoneId, bool IsActive)
{
    public BranchRef Ref => new(Id, RegionId);

    public OrderBranch ToResponse() => new(Id, Code, Name, TimeZoneId);
}

/// <summary>Loading orders within the user's scope, and turning them into responses.</summary>
internal static class OrderViews
{
    public static Task<OrderBranchInfo?> BranchAsync(AppDbContext db, int branchId, CancellationToken ct) =>
        db.Set<Branch>().AsNoTracking()
            .Where(b => b.Id == branchId)
            .Select(b => new OrderBranchInfo(b.Id, b.RegionId, b.Code, b.Name, b.TimeZoneId, b.IsActive))
            .SingleOrDefaultAsync(ct);

    /// <summary>
    /// The order with its lines and units, tracked unless <paramref name="tracked"/> is false,
    /// and its branch; null when there is no such order or it is outside the user's scope, which
    /// the API answers alike with 404.
    /// </summary>
    public static async Task<(Order Order, OrderBranchInfo Branch)?> LoadAsync(
        AppDbContext db, int id, IAuthorizationService authorization, ClaimsPrincipal user, CancellationToken ct, bool tracked = true)
    {
        var query = db.Orders().Include(o => o.Lines).ThenInclude(l => l.Assets).AsSplitQuery();
        var order = await (tracked ? query : query.AsNoTracking()).SingleOrDefaultAsync(o => o.Id == id, ct);
        if (order is null)
        {
            return null;
        }

        var branch = await BranchAsync(db, order.BranchId, ct) ?? throw new InvalidOperationException($"Order {id} has no branch.");
        return await authorization.IsAllowedAsync(user, branch.Ref, Policies.WorkAtBranch) ? (order, branch) : null;
    }

    /// <summary>The orders a user may see: an admin's all, a region manager's region, a staff member's home branch.</summary>
    public static IQueryable<Order> InScope(AppDbContext db, ClaimsPrincipal principal)
    {
        var user = UserScope.From(principal);
        var orders = db.Orders().AsNoTracking();
        return user?.Role switch
        {
            UserRole.Admin => orders,
            UserRole.RegionManager when user.RegionId is { } region =>
                orders.Where(o => db.Set<Branch>().Any(b => b.Id == o.BranchId && b.RegionId == region)),
            UserRole.Staff when user.HomeBranchId is { } home => orders.Where(o => o.BranchId == home),
            _ => orders.Where(o => false),
        };
    }

    /// <summary>The dates the state machine needs, at the order's branch.</summary>
    public static OrderDates DatesOf(Order order, OrderBranchInfo branch, DateTimeOffset now) =>
        new(BranchRules.LocalDate(now, branch.TimeZoneId), order.QuoteValidUntil, order.PickupDate);

    public static async Task<OrderResponse> ToResponseAsync(
        AppDbContext db, Order order, OrderBranchInfo branch, DateTimeOffset now, CancellationToken ct)
    {
        var customer = await db.Set<Customer>().AsNoTracking()
            .Where(c => c.Id == order.CustomerId)
            .Select(c => new OrderCustomer(c.Id, c.Code, c.Name, c.Type))
            .SingleAsync(ct);
        var listIds = order.Lines.Select(l => l.PriceListId).Append(order.PriceListId).Distinct().ToList();
        var priceLists = await db.Set<PriceList>().AsNoTracking()
            .Where(l => listIds.Contains(l.Id))
            .Select(l => new OrderPriceList(l.Id, l.Name, l.ValidFrom, l.CustomerId))
            .ToDictionaryAsync(l => l.Id, ct);
        var productIds = order.Lines.Select(l => l.ProductId).ToList();
        var products = (await db.Products().AsNoTracking()
            .Where(p => productIds.Contains(p.Id))
            .Select(p => new { p.Id, p.Sku, p.Name })
            .ToListAsync(ct)).ToDictionary(p => p.Id, p => (p.Sku, p.Name));
        var assetIds = order.Lines.SelectMany(l => l.Assets).Select(a => a.AssetId).ToList();
        var assets = (await db.Assets().AsNoTracking()
            .Where(a => assetIds.Contains(a.Id))
            .Select(a => new { a.Id, a.AssetTag, a.Status })
            .ToListAsync(ct)).ToDictionary(a => a.Id, a => (a.AssetTag, a.Status));

        var zone = branch.TimeZoneId;
        var currency = order.Currency;
        Money M(decimal amount) => Money.Of(amount, currency);
        DateTimeOffset? Local(DateTimeOffset? instant) => instant is { } at ? BranchTime.AtBranch(at, zone) : null;

        var lines = order.Lines
            .OrderBy(l => products[l.ProductId].Sku, StringComparer.Ordinal)
            .Select(line =>
            {
                var rates = OrderJson.Read<ProductRateCard>(line.RatesSnapshot);
                var breakdown = OrderJson.Read<LineBreakdown>(line.Breakdown);
                IReadOnlyList<QuoteUnit> Working(IEnumerable<BreakdownUnit> units) =>
                    [.. units.Select(u => new QuoteUnit(u.Unit, u.Count, M(u.Rate), M(u.Count * u.Rate)))];
                string[] TagsOf(IEnumerable<int> ids) => [.. ids.Select(id => assets[id].AssetTag).Order(StringComparer.Ordinal)];
                IReadOnlyList<OrderLinePart> parts = breakdown.Parts is { } stored
                    ? [.. stored.Select(p => new OrderLinePart(
                        p.AssetIds.Count,
                        TagsOf(p.AssetIds),
                        Local(p.ReturnedAt),
                        p.IsHalfDay,
                        p.ChargeableDays,
                        PriceCalculator.RateOf(p.Units.Select(u => u.Unit)),
                        Working(p.Units),
                        M(p.RentalCharge),
                        p.MinimumChargeApplied,
                        M(p.Gross)))]
                    :
                    [
                        new OrderLinePart(
                            line.Quantity,
                            TagsOf(line.Assets.Select(a => a.AssetId)),
                            line.Assets.Count > 0 && line.Assets.All(a => a.ReturnedAt == line.Assets[0].ReturnedAt) ? Local(line.Assets[0].ReturnedAt) : null,
                            line.IsHalfDay,
                            line.ChargeableDays,
                            PriceCalculator.RateOf(breakdown.Units.Select(u => u.Unit)),
                            Working(breakdown.Units),
                            M(breakdown.RentalCharge),
                            breakdown.MinimumChargeApplied,
                            M(line.Gross)),
                    ];
                return new OrderLineResponse(
                    line.Id,
                    line.ProductId,
                    products[line.ProductId].Sku,
                    products[line.ProductId].Name,
                    line.Quantity,
                    priceLists[line.PriceListId],
                    new OrderRates(
                        rates.HalfDayRate is { } halfDay ? M(halfDay) : null,
                        M(rates.DayRate),
                        M(rates.WeekRate),
                        M(rates.MonthRate),
                        M(rates.MinimumCharge),
                        rates.WeekendRate is { } weekend ? M(weekend) : null,
                        rates.LongTermRate is { } longTerm ? M(longTerm) : null),
                    line.IsHalfDay,
                    line.ChargeableDays,
                    PriceCalculator.RateOf(breakdown.Units.Select(u => u.Unit)),
                    Working(breakdown.Units),
                    M(breakdown.RentalCharge),
                    breakdown.MinimumChargeApplied,
                    M(line.Gross),
                    M(line.Discount),
                    M(line.Net),
                    parts,
                    [.. line.Assets
                        .Select(a => new OrderUnit(
                            a.AssetId,
                            assets[a.AssetId].AssetTag,
                            assets[a.AssetId].Status,
                            Local(a.PickedUpAt),
                            Local(a.ReturnedAt),
                            a.ReturnCondition,
                            a.ReturnNote))
                        .OrderBy(u => u.AssetTag, StringComparer.Ordinal)]);
            })
            .ToList();

        return new OrderResponse(
            order.Id,
            order.Number,
            order.Status,
            order.Source,
            branch.ToResponse(),
            customer,
            BranchTime.AtBranch(order.PickupAt, zone),
            BranchTime.AtBranch(order.ReturnAt, zone),
            Local(order.ActualPickupAt),
            Local(order.ActualReturnAt),
            order.QuoteValidUntil,
            priceLists[order.PriceListId],
            currency,
            order.DiscountPercent,
            order.TaxRate,
            lines,
            M(order.Gross),
            M(order.Discount),
            M(order.Subtotal),
            M(order.Tax),
            M(order.Total),
            order.Notes,
            OrderStateMachine.AllowedActions(order.Status, DatesOf(order, branch, now)),
            BranchTime.AtBranch(order.CreatedAt, zone),
            ETags.ToVersion(order.RowVersion));
    }
}
