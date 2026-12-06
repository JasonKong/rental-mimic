using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Infrastructure.Security;
using RentalMimic.Api.Modules.Catalogue;

namespace RentalMimic.Api.Modules.Availability;

/// <summary>Units of one product at one branch, for a period given as instants.</summary>
public sealed record AllocationRequest(int BranchId, int ProductId, int Quantity, DateTimeOffset StartAt, DateTimeOffset EndAt)
{
    /// <summary>
    /// Units to take first when they are free, such as those a hold had or those an order had
    /// before an edit; the rest are taken in asset-tag order.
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
public sealed record BlockRequest(IReadOnlyList<int> AssetIds, DateTimeOffset StartAt, DateTimeOffset EndAt, string Note);

public abstract record BlockResult
{
    /// <summary>The assets are blocked; the bookings share <paramref name="GroupId"/>.</summary>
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
    /// Allocates free units in asset-tag order and saves their bookings, inside the caller's
    /// transaction, which must be open and run through the execution strategy. The candidates stay
    /// locked until it ends, so the caller commits or rolls back soon after.
    /// </summary>
    Task<AllocationResult> AllocateAsync(AllocationRequest request, BookingKind kind, CancellationToken ct);

    /// <summary>
    /// Blocks the chosen assets for maintenance, in a transaction of its own that locks them, as
    /// allocation does. A block has no turnaround. It is refused when any of them has a live booking
    /// that conflicts.
    /// </summary>
    Task<BlockResult> BlockAsync(BlockRequest request, CancellationToken ct);

    /// <summary>
    /// Units in service and units free for <paramref name="query"/>, as <c>GET /api/availability</c>
    /// counts them; null when the branch, the product or the period is not valid, with the reasons
    /// added to <paramref name="errors"/> by field.
    /// </summary>
    Task<AvailabilityResponse?> CountAsync(AvailabilityQuery query, Dictionary<string, string[]> errors, CancellationToken ct);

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

internal sealed class AvailabilityService(AppDbContext db, TimeProvider time, ICurrentUser currentUser) : IAvailabilityService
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
        if (kind == BookingKind.Maintenance)
        {
            throw new ArgumentException("Maintenance blocks name their assets; they are not allocated.", nameof(kind));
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
            .OrderBy(c => request.Preferred.Contains(c.Id) ? 0 : 1)
            .ThenBy(c => c.AssetTag, StringComparer.Ordinal)
            .ToList();
        if (free.Count < request.Quantity)
        {
            return new AllocationResult.NotAvailable(free.Count);
        }

        var groupId = Guid.CreateVersion7(now);
        var expiresAt = kind == BookingKind.Hold ? now + HoldRules.Lifetime : (DateTimeOffset?)null;
        var bookings = free.Take(request.Quantity).Select(asset => (asset, booking: new Booking
        {
            GroupId = groupId,
            AssetId = asset.Id,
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
            [.. bookings.Select(b => new AllocatedAsset(b.asset.Id, b.asset.AssetTag, b.booking.Id))],
            blockedUntil,
            expiresAt);
    }

    public Task<BlockResult> BlockAsync(BlockRequest request, CancellationToken ct) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var now = time.GetUtcNow();
            var ids = request.AssetIds.Distinct().Order().ToList();

            // The same locks as allocation, so a block and a hold for one asset never both succeed.
            var parameters = ids.Select((id, i) => new SqlParameter($"@id{i}", id)).ToArray();
            var sql = "SELECT Id, AssetTag FROM Assets WITH (UPDLOCK, ROWLOCK) WHERE Id IN ("
                + string.Join(", ", parameters.Select(p => p.ParameterName)) + ") ORDER BY Id";
            var assets = await db.Database.SqlQueryRaw<Candidate>(sql, parameters).ToListAsync(ct);
            if (assets.Count != ids.Count)
            {
                throw new InvalidOperationException("Every asset to block must exist.");
            }

            var busy = await db.Bookings()
                .Live(now)
                .Overlapping(request.StartAt, request.EndAt)
                .Where(b => ids.Contains(b.AssetId))
                .Select(b => b.AssetId)
                .Distinct()
                .ToListAsync(ct);
            if (busy.Count > 0)
            {
                return (BlockResult)new BlockResult.Busy(
                    [.. assets.Where(a => busy.Contains(a.Id)).Select(a => a.AssetTag).Order(StringComparer.Ordinal)]);
            }

            var groupId = Guid.CreateVersion7(now);
            var bookings = assets.Select(asset => (asset, booking: new Booking
            {
                GroupId = groupId,
                AssetId = asset.Id,
                Kind = BookingKind.Maintenance,
                StartAt = request.StartAt,
                EndAt = request.EndAt,
                BlockedUntil = request.EndAt,
                Status = BookingStatus.Active,
                Note = request.Note,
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

            await transaction.CommitAsync(ct);
            return new BlockResult.Blocked(
                groupId,
                [.. bookings.OrderBy(b => b.asset.AssetTag, StringComparer.Ordinal)
                    .Select(b => new AllocatedAsset(b.asset.Id, b.asset.AssetTag, b.booking.Id))]);
        });

    public Task<AvailabilityResponse?> CountAsync(AvailabilityQuery query, Dictionary<string, string[]> errors, CancellationToken ct) =>
        AvailabilityQueryEndpoints.CountAsync(db, time.GetUtcNow(), query, errors, ct);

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

    private Task<int> ReleaseWhereAsync(IQueryable<Booking> bookings, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var userId = currentUser.UserId;
        return bookings
            .Where(b => b.Status == BookingStatus.Active)
            .ExecuteUpdateAsync(
                set => set
                    .SetProperty(b => b.Status, BookingStatus.Released)
                    .SetProperty(b => b.UpdatedAt, now)
                    .SetProperty(b => b.UpdatedBy, userId),
                ct);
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
