using System.ComponentModel;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Infrastructure.Errors;
using RentalMimic.Api.Infrastructure.Security;
using RentalMimic.Api.Modules.Availability;
using RentalMimic.Api.Modules.Branches;
using RentalMimic.Api.Modules.Catalogue;
using RentalMimic.Api.Modules.Customers;
using RentalMimic.Api.Modules.Pricing;

namespace RentalMimic.Api.Modules.Orders;

/// <summary>An order on the board, with the tags of its units. The times are instants at the branch's offset.</summary>
public sealed record BoardOrder(
    int Id,
    string Number,
    OrderStatus Status,
    int CustomerId,
    string CustomerCode,
    string CustomerName,
    DateTimeOffset PickupAt,
    DateTimeOffset ReturnAt,
    DateOnly QuoteValidUntil,
    Money Total,
    IReadOnlyList<string> Units);

public enum BoardConflictKind
{
    /// <summary>The unit is on an overdue order, and another booking of it starts within 24 hours or has started.</summary>
    Overdue,

    /// <summary>The unit came back late and is still in turnaround over another booking of it.</summary>
    LateReturn,

    /// <summary>The unit is reserved for an order but is no longer in service; it must be swapped at check-out.</summary>
    OutOfService,
}

/// <summary>The booking a late unit runs into: an order's, a hold or a maintenance block.</summary>
public sealed record BoardBooking(BookingKind Kind, DateTimeOffset StartAt, DateTimeOffset EndAt, int? OrderId, string? OrderNumber);

/// <summary>A unit that needs someone's attention, the order it is on and, for a late unit, the booking it runs into.</summary>
public sealed record BoardConflict(
    BoardConflictKind Kind,
    int AssetId,
    string AssetTag,
    AssetStatus AssetStatus,
    int OrderId,
    string OrderNumber,
    BoardBooking? Next);

/// <summary>
/// A branch's day. Pickups and returns are those due on <c>date</c>; overdue orders and conflicts
/// are as of <c>at</c>, the moment the board was read, whatever the date.
/// </summary>
public sealed record BranchBoard(
    OrderBranch Branch,
    DateOnly Date,
    DateTimeOffset At,
    IReadOnlyList<BoardOrder> Pickups,
    IReadOnlyList<BoardOrder> Returns,
    IReadOnlyList<BoardOrder> Overdue,
    IReadOnlyList<BoardOrder> ExpiringQuotes,
    IReadOnlyList<BoardConflict> Conflicts);

public static class BoardEndpoints
{
    /// <summary>Quotes are listed as about to expire when their last valid day is the board's date or one of the next two.</summary>
    public const int ExpiringQuoteDays = 2;

    /// <summary>How far ahead an overdue unit's next booking counts as a conflict.</summary>
    public static readonly TimeSpan ConflictWindow = TimeSpan.FromHours(24);

    public static RouteGroupBuilder MapBoard(this RouteGroupBuilder api)
    {
        api.MapGet("/branches/{id:int}/board", GetAsync)
            .WithName("GetBranchBoard")
            .WithTags("Orders")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);
        return api;
    }

    /// <summary>
    /// The branch's board for a branch-local date, today by default: reserved orders to pick up,
    /// orders on rent to come back that are not yet overdue, overdue orders, quotes whose last
    /// valid day is within two days, and units in conflict. Staff see their home branch's board,
    /// region managers their region's, admins every board.
    /// </summary>
    private static async Task<Results<Ok<BranchBoard>, ProblemHttpResult>> GetAsync(
        int id,
        [Description("A branch-local date, yyyy-MM-dd; today at the branch by default.")] DateOnly? date,
        AppDbContext db,
        IAuthorizationService authorization,
        ClaimsPrincipal user,
        TimeProvider time,
        CancellationToken ct)
    {
        var branch = await OrderViews.BranchAsync(db, id, ct);
        if (branch is null)
        {
            return ApiProblem.NotFound("The branch");
        }

        if (!await authorization.IsAllowedAsync(user, branch.Ref, Policies.WorkAtBranch))
        {
            return ApiProblem.Forbidden("Only people who work at this branch can see its board.");
        }

        var now = time.GetUtcNow();
        var day = date ?? BranchRules.LocalDate(now, branch.TimeZoneId);
        var lastDay = day.AddDays(ExpiringQuoteDays);
        var orders = db.Orders().Where(o => o.BranchId == branch.Id);

        var pickups = await OrdersAsync(db, orders.Where(o => o.Status == OrderStatus.Reserved && o.PickupDate == day), ct);
        var returns = await OrdersAsync(db, orders.Where(o => o.Status == OrderStatus.OnRent && o.ReturnDate == day && o.ReturnAt >= now), ct);
        var overdue = await OrdersAsync(db, orders.Where(o => o.Status == OrderStatus.OnRent && o.ReturnAt < now), ct);
        var quotes = await OrdersAsync(
            db, orders.Where(o => o.Status == OrderStatus.Quote && o.QuoteValidUntil >= day && o.QuoteValidUntil <= lastDay), ct);
        var conflicts = await ConflictsAsync(db, branch, now, ct);

        var all = pickups.Concat(returns).Concat(overdue).Concat(quotes).ToList();
        var ids = all.Select(o => o.Id).Distinct().ToList();
        var units = (await (
                from l in db.OrderLines()
                where ids.Contains(l.OrderId)
                from u in l.Assets
                join a in db.Assets() on u.AssetId equals a.Id
                select new { l.OrderId, a.AssetTag }).ToListAsync(ct))
            .ToLookup(u => u.OrderId, u => u.AssetTag);

        List<BoardOrder> Board(IEnumerable<OrderRow> rows) =>
        [
            .. rows.Select(o => new BoardOrder(
                o.Id,
                o.Number,
                o.Status,
                o.CustomerId,
                o.CustomerCode,
                o.CustomerName,
                BranchTime.AtBranch(o.PickupAt, branch.TimeZoneId),
                BranchTime.AtBranch(o.ReturnAt, branch.TimeZoneId),
                o.QuoteValidUntil,
                Money.Of(o.Total, o.Currency),
                [.. units[o.Id].Order(StringComparer.Ordinal)])),
        ];

        return TypedResults.Ok(new BranchBoard(
            branch.ToResponse(),
            day,
            BranchTime.AtBranch(now, branch.TimeZoneId),
            Board(pickups.OrderBy(o => o.PickupAt).ThenBy(o => o.Id)),
            Board(returns.OrderBy(o => o.ReturnAt).ThenBy(o => o.Id)),
            Board(overdue.OrderBy(o => o.ReturnAt).ThenBy(o => o.Id)),
            Board(quotes.OrderBy(o => o.QuoteValidUntil).ThenBy(o => o.Id)),
            conflicts));
    }

    private sealed record OrderRow(
        int Id,
        string Number,
        OrderStatus Status,
        int CustomerId,
        string CustomerCode,
        string CustomerName,
        DateTimeOffset PickupAt,
        DateTimeOffset ReturnAt,
        DateOnly QuoteValidUntil,
        decimal Total,
        Currency Currency);

    /// <summary>
    /// The orders that match, with their customers. Their ids come first, from an index, and only
    /// then are those orders read: in one query, SQL Server read every order of the branch to find
    /// the overdue orders and the quotes (measured on the large seed in M7).
    /// </summary>
    private static async Task<List<OrderRow>> OrdersAsync(AppDbContext db, IQueryable<Order> orders, CancellationToken ct)
    {
        var ids = await orders.Select(o => o.Id).ToListAsync(ct);
        if (ids.Count == 0)
        {
            return [];
        }

        return await (
            from o in db.Orders()
            where ids.Contains(o.Id)
            join c in db.Set<Customer>() on o.CustomerId equals c.Id
            select new OrderRow(
                o.Id, o.Number, o.Status, o.CustomerId, c.Code, c.Name, o.PickupAt, o.ReturnAt, o.QuoteValidUntil, o.Total, o.Currency))
            .ToListAsync(ct);
    }

    /// <summary>
    /// The branch's units in conflict now. A unit on an overdue order is still out, so any other
    /// live booking of it that starts within <see cref="ConflictWindow"/>, or has started, is in
    /// its way. A unit returned late is blocked until its turnaround ends, which may overlap a
    /// later booking. A reserved unit that is not in service cannot go out.
    /// </summary>
    private static async Task<List<BoardConflict>> ConflictsAsync(AppDbContext db, OrderBranchInfo branch, DateTimeOffset now, CancellationToken ct)
    {
        // Each kind starts from the few rows that can be in conflict and only then reads their units:
        // in one query, SQL Server joined every order line and unit of the branch's history to find
        // them (measured on the large seed in M7).
        //
        // A late return blocks its units for their turnaround after they came back, and no
        // turnaround is longer than a week, so older returns cannot be in the way any more. The two
        // kinds of late order are two queries in one, each reading its own range of the index.
        var returnedSince = now.AddMinutes(-CatalogueRules.MaxTurnaroundMinutes);
        var orders = db.Orders().Where(o => o.BranchId == branch.Id);
        var lateOrders = await orders
            .Where(o => o.Status == OrderStatus.OnRent && o.ReturnAt < now)
            .Select(o => o.Id)
            .Concat(orders
                .Where(o => (o.Status == OrderStatus.Returned || o.Status == OrderStatus.Closed)
                    && o.ActualReturnAt > returnedSince
                    && o.ActualReturnAt > o.ReturnAt)
                .Select(o => o.Id))
            .ToListAsync(ct);
        var late = lateOrders.Count == 0
            ? []
            : await (
                from o in db.Orders()
                where lateOrders.Contains(o.Id)
                from l in o.Lines
                from u in l.Assets
                join b in db.Bookings() on u.BookingId equals b.Id
                where b.Status == BookingStatus.Active && (o.Status == OrderStatus.OnRent || b.BlockedUntil > now)
                select new { OrderId = o.Id, o.Number, o.Status, u.AssetId, BookingId = b.Id, b.StartAt, b.BlockedUntil }).ToListAsync(ct);

        // Units are reserved from the order's branch, and an asset never changes branch.
        var unitsOutOfService = await db.Assets()
            .Where(a => a.BranchId == branch.Id && a.Status != AssetStatus.InService)
            .Select(a => a.Id)
            .ToListAsync(ct);
        var outOfService = unitsOutOfService.Count == 0
            ? []
            : await (
                from o in db.Orders()
                where o.BranchId == branch.Id && o.Status == OrderStatus.Reserved
                from l in o.Lines
                from u in l.Assets
                where unitsOutOfService.Contains(u.AssetId)
                join a in db.Assets() on u.AssetId equals a.Id
                where a.Status != AssetStatus.InService
                select new { OrderId = o.Id, o.Number, o.PickupAt, AssetId = a.Id, a.AssetTag, a.Status }).ToListAsync(ct);

        var conflicts = outOfService
            .OrderBy(o => o.PickupAt)
            .ThenBy(o => o.AssetTag, StringComparer.Ordinal)
            .Select(o => new BoardConflict(BoardConflictKind.OutOfService, o.AssetId, o.AssetTag, o.Status, o.OrderId, o.Number, null))
            .ToList();
        if (late.Count == 0)
        {
            return conflicts;
        }

        var assetIds = late.Select(l => l.AssetId).Distinct().ToList();
        var ownBookings = late.Select(l => l.BookingId).ToList();
        var assets = await db.Assets()
            .Where(a => assetIds.Contains(a.Id))
            .Select(a => new { a.Id, a.AssetTag, a.Status })
            .ToDictionaryAsync(a => a.Id, ct);
        var others = await (
            from b in db.Bookings().Live(now)
            where assetIds.Contains(b.AssetId) && !ownBookings.Contains(b.Id) && b.BlockedUntil > now
            join l in db.OrderLines() on b.OrderLineId equals (int?)l.Id into lines
            from l in lines.DefaultIfEmpty()
            join o in db.Orders() on l.OrderId equals o.Id into owners
            from o in owners.DefaultIfEmpty()
            select new { b.AssetId, b.Kind, b.StartAt, b.EndAt, b.BlockedUntil, OrderId = (int?)o.Id, OrderNumber = o.Number })
            .ToListAsync(ct);

        var horizon = now + ConflictWindow;
        var found =
            from unit in late
            let kind = unit.Status == OrderStatus.OnRent ? BoardConflictKind.Overdue : BoardConflictKind.LateReturn
            from other in others
            where other.AssetId == unit.AssetId
                && (kind == BoardConflictKind.Overdue
                    ? other.StartAt < horizon
                    : other.StartAt < unit.BlockedUntil && unit.StartAt < other.BlockedUntil)
            orderby kind, other.StartAt, assets[unit.AssetId].AssetTag
            select new BoardConflict(
                kind,
                unit.AssetId,
                assets[unit.AssetId].AssetTag,
                assets[unit.AssetId].Status,
                unit.OrderId,
                unit.Number,
                new BoardBooking(
                    other.Kind,
                    BranchTime.AtBranch(other.StartAt, branch.TimeZoneId),
                    BranchTime.AtBranch(other.EndAt, branch.TimeZoneId),
                    other.OrderId,
                    other.OrderNumber));
        return [.. found, .. conflicts];
    }
}
