using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Infrastructure.Security;
using RentalMimic.Api.Modules.Availability;
using RentalMimic.Api.Modules.Branches;
using RentalMimic.Api.Modules.Catalogue;
using RentalMimic.Api.Modules.Pricing;

namespace RentalMimic.Api.Modules.Orders;

/// <summary>A line that could not have its units: the product, how many were asked for and how many are free.</summary>
internal sealed record UnitsShort(int ProductId, string Sku, int Wanted, int Free);

/// <summary>
/// The core of creating and confirming an order (M13), which the staff endpoints and the shop
/// share. It checks no scope, no version and no status, and writes no answer: its callers do.
/// Events name the signed-in user, staff or a customer's login, as the one who acted.
/// </summary>
internal interface IOrderBooking
{
    /// <summary>
    /// Checks the period at the branch (from <paramref name="pickupNotBefore"/>, in opening hours)
    /// and prices the details for their customer with the price list that applies on the pickup date.
    /// </summary>
    Task<OrderEndpoints.PriceResult> PriceAsync(
        OrderBranchInfo branch, IOrderDetails details, DateTimeOffset now, DateTimeOffset pickupNotBefore, CancellationToken ct);

    /// <summary>
    /// Adds a new quote for the priced details, with its number, its validity from today at the
    /// branch and its <c>Created</c> event. The caller saves it.
    /// </summary>
    Task<Order> AddQuoteAsync(
        OrderBranchInfo branch, IOrderDetails details, PricedQuote quote, OrderSource source, DateTimeOffset now, CancellationToken ct);

    /// <summary>
    /// Reserves a quote inside the caller's transaction: converts the signed-in user's live holds
    /// among <paramref name="holdGroupIds"/> at the branch for the order's products, prices the
    /// order from <paramref name="quote"/>, allocates every line, preferring the held units, and
    /// writes the <c>Confirmed</c> event. Returns the first line that cannot have its units; the
    /// caller then rolls back.
    /// </summary>
    Task<UnitsShort?> ReserveAsync(
        Order order, OrderBranchInfo branch, PricedQuote quote, IReadOnlyCollection<Guid> holdGroupIds, DateTimeOffset now, CancellationToken ct);

    /// <summary>
    /// Saves the order, so new lines have IDs, then allocates every line's units for the order's
    /// period, preferring <paramref name="preferred"/> by product. Returns the first line that
    /// cannot have its units; the caller's transaction is then rolled back.
    /// </summary>
    Task<UnitsShort?> AllocateAsync(Order order, OrderBranchInfo branch, IReadOnlyDictionary<int, List<int>> preferred, CancellationToken ct);

    /// <summary>The order's unit tags, in tag order, for its events.</summary>
    Task<IReadOnlyList<string>> TagsAsync(Order order, CancellationToken ct);

    /// <summary>
    /// Cancels a quote or a reserved order inside the caller's transaction: releases its units'
    /// bookings and writes the <c>Cancelled</c> event with the reason, if any.
    /// </summary>
    Task CancelAsync(Order order, string? reason, DateTimeOffset now, CancellationToken ct);
}

internal sealed class OrderBooking(
    AppDbContext db, IAvailabilityService availability, IPricingService pricing, IBranchCalendar calendar, ICurrentUser currentUser)
    : IOrderBooking
{
    public Task<OrderEndpoints.PriceResult> PriceAsync(
        OrderBranchInfo branch, IOrderDetails details, DateTimeOffset now, DateTimeOffset pickupNotBefore, CancellationToken ct) =>
        OrderEndpoints.PriceAsync(pricing, calendar, branch, details.CustomerId, details, now, pickupNotBefore, ct);

    public async Task<Order> AddQuoteAsync(
        OrderBranchInfo branch, IOrderDetails details, PricedQuote quote, OrderSource source, DateTimeOffset now, CancellationToken ct)
    {
        var order = new Order
        {
            Number = OrderNumber.For(branch.Code, await db.NextOrderNumberAsync(ct)),
            BranchId = branch.Id,
            Status = OrderStatus.Quote,
            Source = source,
            QuoteValidUntil = OrderStateMachine.QuoteValidUntil(BranchRules.LocalDate(now, branch.TimeZoneId)),
            Notes = OrderEndpoints.NotesOf(details.Notes),
        };
        OrderPricing.Reprice(order, quote, details.PickupAt, details.ReturnAt);
        order.Events.Add(OrderEndpoints.Event(
            OrderEventType.Created, null, OrderStatus.Quote, now, currentUser, new(Total: OrderPricing.TotalOf(order))));
        db.Add(order);
        return order;
    }

    public async Task<UnitsShort?> ReserveAsync(
        Order order, OrderBranchInfo branch, PricedQuote quote, IReadOnlyCollection<Guid> holdGroupIds, DateTimeOffset now, CancellationToken ct)
    {
        var (localPickup, localReturn) = OrderPricing.LocalPeriod(order, branch.TimeZoneId);
        var held = await ConvertHoldsAsync(order, branch, holdGroupIds, now, ct);
        OrderPricing.Reprice(order, quote, localPickup, localReturn);
        if (await AllocateAsync(order, branch, held, ct) is { } unitsShort)
        {
            return unitsShort;
        }

        var from = order.Status;
        order.Status = OrderStatus.Reserved;
        order.Events.Add(OrderEndpoints.Event(
            OrderEventType.Confirmed,
            from,
            OrderStatus.Reserved,
            now,
            currentUser,
            new(Total: OrderPricing.TotalOf(order), Units: await TagsAsync(order, ct))));
        return null;
    }

    public async Task<UnitsShort?> AllocateAsync(
        Order order, OrderBranchInfo branch, IReadOnlyDictionary<int, List<int>> preferred, CancellationToken ct)
    {
        await db.SaveChangesAsync(ct);
        foreach (var line in order.Lines.OrderBy(l => l.Id))
        {
            var result = await availability.AllocateAsync(
                new AllocationRequest(branch.Id, line.ProductId, line.Quantity, order.PickupAt, order.ReturnAt)
                {
                    Preferred = preferred.GetValueOrDefault(line.ProductId) ?? [],
                    OrderLineId = line.Id,
                },
                BookingKind.Order,
                ct);
            switch (result)
            {
                case AllocationResult.Allocated allocated:
                    line.Assets.AddRange(allocated.Assets.Select(a => new OrderLineAsset { AssetId = a.AssetId, BookingId = a.BookingId }));
                    break;
                case AllocationResult.NotAvailable notAvailable:
                    var sku = await db.Products().Where(p => p.Id == line.ProductId).Select(p => p.Sku).SingleAsync(ct);
                    return new UnitsShort(line.ProductId, sku, line.Quantity, notAvailable.Free);
                default:
                    throw new InvalidOperationException("Unknown allocation result.");
            }
        }

        return null;
    }

    public async Task<IReadOnlyList<string>> TagsAsync(Order order, CancellationToken ct)
    {
        var ids = order.Lines.SelectMany(l => l.Assets).Select(a => a.AssetId).ToList();
        return await db.Assets().Where(a => ids.Contains(a.Id)).OrderBy(a => a.AssetTag).Select(a => a.AssetTag).ToListAsync(ct);
    }

    public async Task CancelAsync(Order order, string? reason, DateTimeOffset now, CancellationToken ct)
    {
        await availability.ReleaseBookingsAsync([.. order.Lines.SelectMany(l => l.Assets).Select(a => a.BookingId)], ct);
        var from = order.Status;
        order.Status = OrderStatus.Cancelled;
        order.Events.Add(OrderEndpoints.Event(
            OrderEventType.Cancelled, from, OrderStatus.Cancelled, now, currentUser, new(Reason: OrderEndpoints.NotesOf(reason))));
    }

    /// <summary>
    /// Releases the signed-in user's live holds among <paramref name="groupIds"/> at the order's
    /// branch for the order's products, and returns their units by product, to be preferred.
    /// </summary>
    private async Task<Dictionary<int, List<int>>> ConvertHoldsAsync(
        Order order, OrderBranchInfo branch, IReadOnlyCollection<Guid> groupIds, DateTimeOffset now, CancellationToken ct)
    {
        if (groupIds.Count == 0)
        {
            return [];
        }

        var userId = currentUser.UserId;
        var products = order.Lines.Select(l => l.ProductId).ToList();
        var ids = groupIds.Distinct().ToList();
        var holds = await (
            from b in db.Bookings()
            join a in db.Assets() on b.AssetId equals a.Id
            where ids.Contains(b.GroupId)
                && b.Kind == BookingKind.Hold
                && b.Status == BookingStatus.Active
                && b.ExpiresAt > now
                && b.CreatedBy == userId
                && a.BranchId == branch.Id
                && products.Contains(a.ProductId)
            select new { b.GroupId, AssetId = a.Id, a.ProductId }).ToListAsync(ct);
        foreach (var group in holds.Select(h => h.GroupId).Distinct())
        {
            await availability.ReleaseAsync(group, ct);
        }

        return holds.GroupBy(h => h.ProductId).ToDictionary(g => g.Key, g => g.Select(h => h.AssetId).ToList());
    }
}
