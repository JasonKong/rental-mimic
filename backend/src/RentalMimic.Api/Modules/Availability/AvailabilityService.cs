using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Infrastructure.Security;
using RentalMimic.Api.Modules.Catalogue;
using RentalMimic.Api.Modules.LiveBoard;

namespace RentalMimic.Api.Modules.Availability;

/// <summary>Units of one product at one branch, for a period given as instants.</summary>
public sealed record AllocationRequest(int BranchId, int ProductId, int Quantity, DateTimeOffset StartAt, DateTimeOffset EndAt)
{
    /// <summary>
    /// Units to take first when they are free, such as those a hold had or those an order had
    /// before an edit; the rest are taken by best fit (<see cref="BestFit"/>).
    /// </summary>
    public IReadOnlyCollection<int> Preferred { get; init; } = [];

    /// <summary>Take only <see cref="Preferred"/> units, as a swap at check-out does; no other unit is allocated.</summary>
    public bool PreferredOnly { get; init; }

    /// <summary>The order line the bookings are for: set for order bookings, and only for them.</summary>
    public int? OrderLineId { get; init; }
}

/// <summary>One product at one branch over a branch-local period, as <c>GET /api/availability</c> asks for it.</summary>
public sealed record AvailabilityQuery(int BranchId, int ProductId, DateTime From, DateTime To)
{
    /// <summary>
    /// Bookings to count as released, such as an order's own while it is edited: saving the edit
    /// gives them up and allocates again.
    /// </summary>
    public IReadOnlyCollection<int> IgnoredBookingIds { get; init; } = [];
}

/// <summary>Chosen assets blocked for maintenance over a period given as instants.</summary>
public sealed record BlockRequest(
    IReadOnlyList<int> AssetIds, DateTimeOffset StartAt, DateTimeOffset EndAt, string Note, BookingPurpose? Purpose = null);

/// <summary>Chosen assets moving to another branch: from the planned dispatch, planned to arrive at <paramref name="ArriveAt"/> (M8).</summary>
/// <summary>The units a transfer takes, from its planned dispatch to its planned arrival; <c>Note</c> names the transfer and where it goes.</summary>
public sealed record TransferBookingRequest(IReadOnlyList<int> AssetIds, DateTimeOffset DispatchAt, DateTimeOffset ArriveAt, string Note);

public abstract record BlockResult
{
    /// <summary>The assets are booked; the bookings share <paramref name="GroupId"/>.</summary>
    public sealed record Blocked(Guid GroupId, IReadOnlyList<AllocatedAsset> Assets) : BlockResult;

    /// <summary>These assets have live bookings in the period; nothing was blocked.</summary>
    public sealed record Busy(IReadOnlyList<string> AssetTags) : BlockResult;
}

/// <summary>One allocated unit.</summary>
public sealed record AllocatedAsset(int AssetId, string AssetTag, int BookingId);

public abstract record AllocationResult
{
    /// <summary>The bookings were made; they share <paramref name="GroupId"/>.</summary>
    public sealed record Allocated(
        Guid GroupId, IReadOnlyList<AllocatedAsset> Assets, DateTimeOffset BlockedUntil, DateTimeOffset? ExpiresAt)
        : AllocationResult;

    /// <summary>Fewer units are free than were asked for; nothing was booked.</summary>
    public sealed record NotAvailable(int Free) : AllocationResult;
}

/// <summary>
/// Books units without ever booking one twice. Holds are placed here; from M5 on, orders allocate
/// inside their own transactions through <see cref="AllocateAsync"/>.
/// </summary>
public interface IAvailabilityService
{
    /// <summary>
    /// Places a hold that lasts <see cref="HoldRules.Lifetime"/>, in a transaction of
    /// its own that is retried when SQL Server picks it as a deadlock victim.
    /// </summary>
    Task<AllocationResult> HoldAsync(AllocationRequest request, CancellationToken ct);

    /// <summary>
    /// Allocates free units by best fit (<see cref="BestFit"/>), after any the caller prefers, and
    /// saves their bookings, inside the caller's transaction, which must be open and run through the
    /// execution strategy. The candidates stay locked until it ends, so the caller commits or rolls
    /// back soon after.
    /// </summary>
    Task<AllocationResult> AllocateAsync(AllocationRequest request, BookingKind kind, CancellationToken ct);

    /// <summary>
    /// Blocks the chosen assets for maintenance, in a transaction of its own that locks them, as
    /// allocation does. A block has no turnaround. It is refused when any of them has a live booking
    /// that conflicts.
    /// </summary>
    Task<BlockResult> BlockAsync(BlockRequest request, CancellationToken ct);

    /// <summary>
    /// Books the chosen assets for a transfer (M8), inside the caller's transaction, which must be
    /// open and run through the execution strategy: from the planned dispatch, ending at the planned
    /// arrival and blocking the units without end (<see cref="TransferBookings.OpenEnd"/>) until they
    /// are received. The assets are locked as allocation locks them. It is refused when any of them
    /// has a live booking that blocks it after the dispatch.
    /// </summary>
    Task<BlockResult> BookTransferAsync(TransferBookingRequest request, CancellationToken ct);

    /// <summary>
    /// Starts the active transfer bookings among <paramref name="bookingIds"/> at
    /// <paramref name="dispatchedAt"/> when the units left before the planned dispatch. Saves inside
    /// the caller's transaction.
    /// </summary>
    Task StartTransferAsync(IReadOnlyCollection<int> bookingIds, DateTimeOffset dispatchedAt, CancellationToken ct);

    /// <summary>
    /// Ends the active transfer bookings among <paramref name="bookingIds"/> at
    /// <paramref name="receivedAt"/>, with no turnaround: the units are free at their new branch from
    /// then on. Saves inside the caller's transaction.
    /// </summary>
    Task EndTransferAsync(IReadOnlyCollection<int> bookingIds, DateTimeOffset receivedAt, CancellationToken ct);

    /// <summary>
    /// Units in service and units free for <paramref name="query"/>, as <c>GET /api/availability</c>
    /// counts them; null when the branch, the product or the period is not valid, with the reasons
    /// added to <paramref name="errors"/> by field.
    /// </summary>
    Task<AvailabilityResponse?> CountAsync(AvailabilityQuery query, Dictionary<string, string[]> errors, CancellationToken ct);

    /// <summary>
    /// Units free at one branch for each of the products, counted as <see cref="CountAsync"/>
    /// counts one, in a single query; a product with no unit in service there has 0. Null when the
    /// branch or the period is not valid, with the reasons added to <paramref name="errors"/>.
    /// </summary>
    Task<IReadOnlyDictionary<int, int>?> FreeCountsAsync(
        int branchId, IReadOnlyCollection<int> productIds, DateTime from, DateTime to, Dictionary<string, string[]> errors, CancellationToken ct);

    /// <summary>
    /// Units free for each of several periods at one branch for one product (M18), with the units
    /// and their live bookings read once for the whole span (see <see cref="ShiftedAvailability"/>).
    /// The result has one count for each period, in order. A product or branch that does not exist
    /// has none free.
    /// </summary>
    Task<IReadOnlyList<int>> FreeForPeriodsAsync(
        int branchId, int productId, IReadOnlyList<(DateTimeOffset Start, DateTimeOffset End)> periods, CancellationToken ct);

    /// <summary>Releases the active bookings of a group; returns how many.</summary>
    Task<int> ReleaseAsync(Guid groupId, CancellationToken ct);

    /// <summary>
    /// Releases the active bookings among <paramref name="bookingIds"/>, inside the caller's
    /// transaction when one is open; returns how many.
    /// </summary>
    Task<int> ReleaseBookingsAsync(IReadOnlyCollection<int> bookingIds, CancellationToken ct);

    /// <summary>
    /// Ends the active bookings among <paramref name="bookingIds"/> at <paramref name="endAt"/>,
    /// an order's actual return, and keeps the turnaround they were booked with. A booking may end
    /// earlier or later than planned, even over a later booking: the unit really was not back. One
    /// that has not started by then is released instead. Saves inside the caller's transaction.
    /// </summary>
    Task EndBookingsAsync(IReadOnlyCollection<int> bookingIds, DateTimeOffset endAt, CancellationToken ct);
}

internal sealed class AvailabilityService(AppDbContext db, TimeProvider time, ICurrentUser currentUser, BoardChanges board)
    : IAvailabilityService
{
    private sealed record Candidate(int Id, string AssetTag);

    public Task<AllocationResult> HoldAsync(AllocationRequest request, CancellationToken ct) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var result = await AllocateAsync(request, BookingKind.Hold, ct);
            if (result is AllocationResult.Allocated)
            {
                await transaction.CommitAsync(ct);
            }

            return result;
        });

    public async Task<AllocationResult> AllocateAsync(AllocationRequest request, BookingKind kind, CancellationToken ct)
    {
        if (kind is BookingKind.Maintenance or BookingKind.Transfer)
        {
            throw new ArgumentException("Maintenance blocks and transfers name their assets; they are not allocated.", nameof(kind));
        }

        if (db.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("Allocation locks its candidates, so it needs an open transaction.");
        }

        if ((kind == BookingKind.Order) != (request.OrderLineId is not null))
        {
            throw new ArgumentException("Order bookings, and only they, name their order line.", nameof(request));
        }

        var now = time.GetUtcNow();
        var turnaround = await db.Products()
            .Where(p => p.Id == request.ProductId)
            .Select(p => p.TurnaroundMinutes)
            .SingleAsync(ct);
        var blockedUntil = BookingOverlap.BlockedUntil(request.EndAt, turnaround);

        // Every allocation of this product at this branch waits here until the one before it ends.
        var candidates = await db.Database.SqlQuery<Candidate>(
            $"""
            SELECT Id, AssetTag FROM Assets WITH (UPDLOCK, ROWLOCK)
            WHERE ProductId = {request.ProductId} AND BranchId = {request.BranchId} AND Status = 'InService'
            ORDER BY Id
            """).ToListAsync(ct);
        var ids = candidates.Select(c => c.Id).ToList();
        var busy = await db.Bookings()
            .Live(now)
            .Overlapping(request.StartAt, blockedUntil)
            .Where(b => ids.Contains(b.AssetId))
            .Select(b => b.AssetId)
            .Distinct()
            .ToListAsync(ct);

        var free = candidates
            .Where(c => !busy.Contains(c.Id) && (!request.PreferredOnly || request.Preferred.Contains(c.Id)))
            .ToList();
        if (free.Count < request.Quantity)
        {
            return new AllocationResult.NotAvailable(free.Count);
        }

        // Best fit (M8): each free unit's live bookings on either side of the period, still under
        // the locks taken above. Every live booking of a free unit lies on one side or the other.
        var freeIds = free.Select(c => c.Id).ToList();
        var neighbours = await db.Bookings()
            .Live(now)
            .Where(b => freeIds.Contains(b.AssetId))
            .GroupBy(b => b.AssetId)
            .Select(g => new
            {
                AssetId = g.Key,
                PreviousEnd = g.Where(b => b.BlockedUntil <= request.StartAt).Max(b => (DateTimeOffset?)b.BlockedUntil),
                NextStart = g.Where(b => b.StartAt >= blockedUntil).Min(b => (DateTimeOffset?)b.StartAt),
            })
            .ToDictionaryAsync(n => n.AssetId, ct);
        var ranked = BestFit.Rank(
            request.StartAt,
            blockedUntil,
            now,
            free.Select(c =>
            {
                var n = neighbours.GetValueOrDefault(c.Id);
                return new BestFitCandidate(c.Id, c.AssetTag, n?.PreviousEnd, n?.NextStart) { Preferred = request.Preferred.Contains(c.Id) };
            }));

        var groupId = Guid.CreateVersion7(now);
        var expiresAt = kind == BookingKind.Hold ? now + HoldRules.Lifetime : (DateTimeOffset?)null;
        var bookings = ranked.Take(request.Quantity).Select(asset => (asset, booking: new Booking
        {
            GroupId = groupId,
            AssetId = asset.AssetId,
            Kind = kind,
            StartAt = request.StartAt,
            EndAt = request.EndAt,
            BlockedUntil = blockedUntil,
            Status = BookingStatus.Active,
            ExpiresAt = expiresAt,
            OrderLineId = request.OrderLineId,
        })).ToList();
        db.Bookings().AddRange(bookings.Select(b => b.booking));
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch
        {
            // A retry starts again from a clean change tracker.
            foreach (var (_, booking) in bookings)
            {
                db.Entry(booking).State = EntityState.Detached;
            }

            throw;
        }

        return new AllocationResult.Allocated(
            groupId,
            [.. bookings.Select(b => new AllocatedAsset(b.asset.AssetId, b.asset.AssetTag, b.booking.Id))],
            blockedUntil,
            expiresAt);
    }

    public Task<BlockResult> BlockAsync(BlockRequest request, CancellationToken ct) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var result = await BookChosenAsync(
                request.AssetIds, BookingKind.Maintenance, request.StartAt, request.EndAt, request.EndAt, request.Note, ct, request.Purpose);
            if (result is BlockResult.Blocked)
            {
                await transaction.CommitAsync(ct);
            }

            return result;
        });

    public Task<BlockResult> BookTransferAsync(TransferBookingRequest request, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("A transfer locks its assets, so it needs an open transaction.");
        }

        return BookChosenAsync(
            request.AssetIds, BookingKind.Transfer, request.DispatchAt, request.ArriveAt, TransferBookings.OpenEnd, request.Note, ct);
    }

    public async Task StartTransferAsync(IReadOnlyCollection<int> bookingIds, DateTimeOffset dispatchedAt, CancellationToken ct)
    {
        foreach (var booking in await ActiveTransfersAsync(bookingIds, ct))
        {
            if (dispatchedAt < booking.StartAt)
            {
                booking.StartAt = dispatchedAt;
            }
        }

        await db.SaveChangesAsync(ct);
    }

    public async Task EndTransferAsync(IReadOnlyCollection<int> bookingIds, DateTimeOffset receivedAt, CancellationToken ct)
    {
        foreach (var booking in await ActiveTransfersAsync(bookingIds, ct))
        {
            booking.EndAt = receivedAt;
            booking.BlockedUntil = receivedAt;
        }

        await db.SaveChangesAsync(ct);
    }

    private Task<List<Booking>> ActiveTransfersAsync(IReadOnlyCollection<int> bookingIds, CancellationToken ct) =>
        db.Bookings()
            .Where(b => bookingIds.Contains(b.Id) && b.Kind == BookingKind.Transfer && b.Status == BookingStatus.Active)
            .ToListAsync(ct);

    /// <summary>
    /// Locks the chosen assets as allocation does, so a block or a transfer and a hold for one asset
    /// never both succeed; refuses when any has a live booking that conflicts with
    /// [<paramref name="startAt"/>, <paramref name="blockedUntil"/>); otherwise books them all.
    /// </summary>
    private async Task<BlockResult> BookChosenAsync(
        IReadOnlyList<int> assetIds,
        BookingKind kind,
        DateTimeOffset startAt,
        DateTimeOffset endAt,
        DateTimeOffset blockedUntil,
        string? note,
        CancellationToken ct,
        BookingPurpose? purpose = null)
    {
        var now = time.GetUtcNow();
        var ids = assetIds.Distinct().Order().ToList();
        var parameters = ids.Select((id, i) => new SqlParameter($"@id{i}", id)).ToArray();
        var sql = "SELECT Id, AssetTag FROM Assets WITH (UPDLOCK, ROWLOCK) WHERE Id IN ("
            + string.Join(", ", parameters.Select(p => p.ParameterName)) + ") ORDER BY Id";
        var assets = await db.Database.SqlQueryRaw<Candidate>(sql, parameters).ToListAsync(ct);
        if (assets.Count != ids.Count)
        {
            throw new InvalidOperationException("Every asset to book must exist.");
        }

        var busy = await db.Bookings()
            .Live(now)
            .Overlapping(startAt, blockedUntil)
            .Where(b => ids.Contains(b.AssetId))
            .Select(b => b.AssetId)
            .Distinct()
            .ToListAsync(ct);
        if (busy.Count > 0)
        {
            return new BlockResult.Busy(
                [.. assets.Where(a => busy.Contains(a.Id)).Select(a => a.AssetTag).Order(StringComparer.Ordinal)]);
        }

        var groupId = Guid.CreateVersion7(now);
        var bookings = assets.Select(asset => (asset, booking: new Booking
        {
            GroupId = groupId,
            AssetId = asset.Id,
            Kind = kind,
            StartAt = startAt,
            EndAt = endAt,
            BlockedUntil = blockedUntil,
            Status = BookingStatus.Active,
            Note = note,
            Purpose = purpose,
        })).ToList();
        db.Bookings().AddRange(bookings.Select(b => b.booking));
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch
        {
            foreach (var (_, booking) in bookings)
            {
                db.Entry(booking).State = EntityState.Detached;
            }

            throw;
        }

        return new BlockResult.Blocked(
            groupId,
            [.. bookings.OrderBy(b => b.asset.AssetTag, StringComparer.Ordinal)
                .Select(b => new AllocatedAsset(b.asset.Id, b.asset.AssetTag, b.booking.Id))]);
    }

    public Task<AvailabilityResponse?> CountAsync(AvailabilityQuery query, Dictionary<string, string[]> errors, CancellationToken ct) =>
        AvailabilityQueryEndpoints.CountAsync(db, time.GetUtcNow(), query, errors, ct);

    public Task<IReadOnlyDictionary<int, int>?> FreeCountsAsync(
        int branchId, IReadOnlyCollection<int> productIds, DateTime from, DateTime to, Dictionary<string, string[]> errors, CancellationToken ct) =>
        AvailabilityQueryEndpoints.FreeCountsAsync(db, time.GetUtcNow(), branchId, productIds, from, to, errors, ct);

    public async Task<IReadOnlyList<int>> FreeForPeriodsAsync(
        int branchId, int productId, IReadOnlyList<(DateTimeOffset Start, DateTimeOffset End)> periods, CancellationToken ct)
    {
        if (periods.Count == 0)
        {
            return [];
        }

        var turnaround = await db.Products().Where(p => p.Id == productId).Select(p => (int?)p.TurnaroundMinutes).SingleOrDefaultAsync(ct);
        var unitIds = await db.Assets()
            .Where(a => a.ProductId == productId && a.BranchId == branchId && a.Status == AssetStatus.InService)
            .Select(a => a.Id)
            .ToListAsync(ct);
        if (turnaround is null || unitIds.Count == 0)
        {
            return [.. periods.Select(_ => 0)];
        }

        var from = periods.Min(p => p.Start);
        var until = BookingOverlap.BlockedUntil(periods.Max(p => p.End), turnaround.Value);
        var bookings = await db.Bookings()
            .Live(time.GetUtcNow())
            .Overlapping(from, until)
            .Where(b => unitIds.Contains(b.AssetId))
            .Select(b => new UnitBooking(b.AssetId, b.StartAt, b.BlockedUntil))
            .ToListAsync(ct);
        return [.. periods.Select(p => ShiftedAvailability.Free(unitIds, bookings, p.Start, p.End, turnaround.Value))];
    }

    public Task<int> ReleaseAsync(Guid groupId, CancellationToken ct) =>
        ReleaseWhereAsync(db.Bookings().Where(b => b.GroupId == groupId), ct);

    public Task<int> ReleaseBookingsAsync(IReadOnlyCollection<int> bookingIds, CancellationToken ct) =>
        bookingIds.Count == 0 ? Task.FromResult(0) : ReleaseWhereAsync(db.Bookings().Where(b => bookingIds.Contains(b.Id)), ct);

    public async Task EndBookingsAsync(IReadOnlyCollection<int> bookingIds, DateTimeOffset endAt, CancellationToken ct)
    {
        if (bookingIds.Count == 0)
        {
            return;
        }

        var bookings = await db.Bookings()
            .Where(b => bookingIds.Contains(b.Id) && b.Status == BookingStatus.Active)
            .ToListAsync(ct);
        foreach (var booking in bookings)
        {
            if (endAt <= booking.StartAt)
            {
                booking.Status = BookingStatus.Released;
                continue;
            }

            var turnaround = booking.BlockedUntil - booking.EndAt;
            booking.EndAt = endAt;
            booking.BlockedUntil = endAt + turnaround;
        }

        await db.SaveChangesAsync(ct);
    }

    /// <summary>Releases the active ones, around the change tracker, so it tells the boards itself.</summary>
    private async Task<int> ReleaseWhereAsync(IQueryable<Booking> bookings, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var userId = currentUser.UserId;
        var active = bookings.Where(b => b.Status == BookingStatus.Active);
        var assets = await board.AssetsOfAsync(active, ct);
        var released = await active.ExecuteUpdateAsync(
            set => set
                .SetProperty(b => b.Status, BookingStatus.Released)
                .SetProperty(b => b.UpdatedAt, now)
                .SetProperty(b => b.UpdatedBy, userId),
            ct);
        if (released > 0)
        {
            await board.AssetsChangedAsync(db, assets, ct);
        }

        return released;
    }
}

/// <summary>The booking rules as query filters. Each names the status as a literal, so SQL Server can use the filtered indexes.</summary>
internal static class BookingQueries
{
    /// <summary>Rule 3: active, and for a hold, not yet expired.</summary>
    public static IQueryable<Booking> Live(this IQueryable<Booking> bookings, DateTimeOffset now) =>
        bookings.Where(b => b.Status == BookingStatus.Active && (b.ExpiresAt == null || b.ExpiresAt > now));

    /// <summary>Rule 2: the bookings that conflict with one that starts at <paramref name="startAt"/> and blocks its asset until <paramref name="blockedUntil"/>.</summary>
    public static IQueryable<Booking> Overlapping(
        this IQueryable<Booking> bookings, DateTimeOffset startAt, DateTimeOffset blockedUntil) =>
        bookings.Where(b => b.StartAt < blockedUntil && startAt < b.BlockedUntil);
}
