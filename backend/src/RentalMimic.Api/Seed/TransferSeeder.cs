using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Infrastructure.Security;
using RentalMimic.Api.Modules.Availability;
using RentalMimic.Api.Modules.Branches;
using RentalMimic.Api.Modules.Catalogue;
using RentalMimic.Api.Modules.Transfers;

namespace RentalMimic.Api.Seed;

/// <summary>
/// Adds <see cref="TransferSeedData.Transfers"/> to every region with two active branches or more
/// that has no transfer yet, as the API would have made and moved them: requested by the region's
/// manager, dispatched by the source's staff and received by the destination's. Each takes units
/// with nothing booked from its dispatch on, so a unit received at the destination leaves no
/// booking behind at the source.
/// </summary>
internal sealed class TransferSeeder(
    AppDbContext db, IAvailabilityService availability, IAssetMoves moves, IBranchCalendar calendar, TimeProvider time)
{
    private sealed record BranchInfo(int Id, string Code, string TimeZoneId, int RegionId);

    public async Task<int> AddMissingAsync(int adminId, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var branches = await db.Branches()
            .Where(b => b.IsActive)
            .OrderBy(b => b.Code)
            .Select(b => new BranchInfo(b.Id, b.Code, b.TimeZoneId, b.RegionId))
            .ToListAsync(ct);
        var withTransfers = await db.Transfers().Select(t => t.FromBranchId).Distinct().ToListAsync(ct);
        var users = await db.Users.Where(u => u.Kind == UserKind.Staff).Select(u => new { u.Id, u.HomeBranchId, u.RegionId }).OrderBy(u => u.Id).ToListAsync(ct);
        int StaffOf(BranchInfo branch) => users.FirstOrDefault(u => u.HomeBranchId == branch.Id)?.Id ?? adminId;
        int ManagerOf(int regionId) => users.FirstOrDefault(u => u.RegionId == regionId && u.HomeBranchId == null)?.Id ?? adminId;

        var added = 0;
        foreach (var region in branches.GroupBy(b => b.RegionId))
        {
            if (region.Take(2).ToList() is not [var from, var to] || region.Any(b => withTransfers.Contains(b.Id)))
            {
                continue;
            }

            var taken = new HashSet<int>();
            foreach (var seed in TransferSeedData.Transfers)
            {
                if (await AddAsync(seed, from, to, ManagerOf(region.Key), StaffOf(from), StaffOf(to), taken, now, ct))
                {
                    added++;
                }
            }
        }

        return added;
    }

    private async Task<bool> AddAsync(
        TransferSeed seed, BranchInfo from, BranchInfo to, int manager, int sender, int receiver, HashSet<int> taken, DateTimeOffset now, CancellationToken ct)
    {
        var today = BranchRules.LocalDate(now, from.TimeZoneId);
        if (await OpenDayAsync(from, today.AddDays(seed.DispatchDay), seed.DispatchDay >= 0 ? 1 : -1, ct) is not { } dispatchDay
            || await OpenDayAsync(to, Later(today.AddDays(seed.ArriveDay), dispatchDay.Date), 1, ct) is not { } arriveDay
            || BranchTime.ToInstant(dispatchDay.Date.ToDateTime(dispatchDay.OpensAt!.Value.AddHours(1)), from.TimeZoneId) is not { } dispatchAt
            || BranchTime.ToInstant(arriveDay.Date.ToDateTime(arriveDay.ClosesAt!.Value.AddHours(-1)), to.TimeZoneId) is not { } arriveAt
            || arriveAt <= dispatchAt)
        {
            return false;
        }

        var units = await FreeUnitsAsync(from, seed.Units, dispatchAt, taken, now, ct);
        if (units is null)
        {
            return false;
        }

        var requestedAt = Earlier(now.AddHours(-2), dispatchAt.AddDays(-3));
        var transfer = new Transfer
        {
            FromBranchId = from.Id,
            ToBranchId = to.Id,
            DispatchAt = dispatchAt,
            ArriveAt = arriveAt,
            DispatchDate = dispatchDay.Date,
            ArriveDate = arriveDay.Date,
            Note = seed.Note,
        };
        db.Transfers().Add(transfer);
        await db.SaveChangesAsync(ct);

        var booked = await availability.BookTransferAsync(
            new TransferBookingRequest(units, dispatchAt, arriveAt, $"{transfer.Number} to {to.Code}"), ct);
        if (booked is not BlockResult.Blocked blocked)
        {
            throw new InvalidOperationException($"The seed chose units for {transfer.Number} that are not free.");
        }

        transfer.Assets.AddRange(blocked.Assets.Select(a => new TransferAsset { AssetId = a.AssetId, BookingId = a.BookingId }));
        taken.UnionWith(units);
        var bookingIds = blocked.Assets.Select(a => a.BookingId).ToList();
        if (seed.Status is TransferStatus.InTransit or TransferStatus.Received)
        {
            var dispatchedAt = Earlier(dispatchAt.AddMinutes(10), now.AddMinutes(-30));
            await availability.StartTransferAsync(bookingIds, dispatchedAt, ct);
            (transfer.Status, transfer.DispatchedAt, transfer.DispatchedBy) = (TransferStatus.InTransit, dispatchedAt, sender);
        }

        if (seed.Status == TransferStatus.Received)
        {
            var receivedAt = Earlier(arriveAt.AddMinutes(-20), now.AddMinutes(-20));
            await availability.EndTransferAsync(bookingIds, receivedAt, ct);
            await moves.MoveAsync(units, to.Id, ct);
            (transfer.Status, transfer.ReceivedAt, transfer.ReceivedBy) = (TransferStatus.Received, receivedAt, receiver);
        }

        if (seed.Status == TransferStatus.Cancelled)
        {
            await availability.ReleaseBookingsAsync(bookingIds, ct);
            (transfer.Status, transfer.CancelledAt, transfer.CancelledBy, transfer.CancelReason) =
                (TransferStatus.Cancelled, Earlier(requestedAt.AddDays(1), now.AddMinutes(-10)), manager, seed.Reason);
        }

        await db.SaveChangesAsync(ct);

        // The audit columns record when the seed ran; the transfer was requested when its story began.
        await db.Transfers()
            .Where(t => t.Id == transfer.Id)
            .ExecuteUpdateAsync(set => set.SetProperty(t => t.CreatedAt, requestedAt).SetProperty(t => t.CreatedBy, manager), ct);
        return true;
    }

    /// <summary>
    /// <paramref name="count"/> units of one product, in tag order, at the source and in service,
    /// with no live booking that ends after <paramref name="dispatchAt"/>; from a product with a
    /// unit more than that, so the source keeps one.
    /// </summary>
    private async Task<List<int>?> FreeUnitsAsync(
        BranchInfo from, int count, DateTimeOffset dispatchAt, HashSet<int> taken, DateTimeOffset now, CancellationToken ct)
    {
        var busy = db.Bookings().Live(now).Where(b => b.BlockedUntil > dispatchAt).Select(b => b.AssetId);
        var free = await db.Assets()
            .Where(a => a.BranchId == from.Id && a.Status == AssetStatus.InService && !busy.Contains(a.Id))
            .OrderBy(a => a.AssetTag)
            .Select(a => new { a.Id, a.ProductId })
            .ToListAsync(ct);
        var inService = await db.Assets()
            .Where(a => a.BranchId == from.Id && a.Status == AssetStatus.InService)
            .GroupBy(a => a.ProductId)
            .Select(g => new { ProductId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.ProductId, g => g.Count, ct);
        return free
            .Where(a => !taken.Contains(a.Id))
            .GroupBy(a => a.ProductId)
            .Where(g => g.Count() >= count && inService[g.Key] > count)
            .Select(g => g.Take(count).Select(a => a.Id).ToList())
            .FirstOrDefault();
    }

    /// <summary>
    /// The first open day at the branch from <paramref name="date"/>, within two weeks in the
    /// direction of <paramref name="step"/>: later for today and the days ahead, earlier for the days before.
    /// </summary>
    private async Task<CalendarDay?> OpenDayAsync(BranchInfo branch, DateOnly date, int step, CancellationToken ct)
    {
        var days = await calendar.GetAsync(branch.Id, step > 0 ? date : date.AddDays(-13), step > 0 ? date.AddDays(13) : date, ct) ?? [];
        return step > 0 ? days.FirstOrDefault(d => d.IsOpen) : days.LastOrDefault(d => d.IsOpen);
    }

    private static DateOnly Later(DateOnly a, DateOnly b) => a > b ? a : b;

    private static DateTimeOffset Earlier(DateTimeOffset a, DateTimeOffset b) => a < b ? a : b;
}
