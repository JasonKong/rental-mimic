using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Modules.Availability;
using RentalMimic.Api.Modules.Branches;
using RentalMimic.Api.Modules.Catalogue;

namespace RentalMimic.Api.Seed;

/// <summary>
/// For each branch (M22): a closed repair by an outside repairer, with its parts and labour, and a
/// repair booked a few weeks ahead. A branch that has a repair with a repairer already is left alone.
/// </summary>
internal sealed class RepairSeeder(AppDbContext db, TimeProvider time)
{
    private const int BookedDaysAhead = 40;

    public async Task<int> AddMissingAsync(int adminId, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var done = await (
            from r in db.Repairs()
            join a in db.Assets() on r.AssetId equals a.Id
            where r.Repairer != null
            select a.BranchId).Distinct().ToListAsync(ct);
        var branches = await db.Branches().Where(b => b.IsActive && !done.Contains(b.Id)).OrderBy(b => b.Code)
            .Select(b => new { b.Id, b.TimeZoneId }).ToListAsync(ct);
        var added = 0;
        foreach (var branch in branches)
        {
            var units = await db.Assets()
                .Where(a => a.BranchId == branch.Id && a.Status == AssetStatus.InService && !db.Repairs().Any(r => r.AssetId == a.Id))
                .OrderByDescending(a => a.AssetTag)
                .Select(a => a.Id)
                .Take(20)
                .ToListAsync(ct);
            if (units.Count < 2)
            {
                continue;
            }

            db.Repairs().Add(Closed(units[0], now, adminId));
            db.AssetStatusChanges().AddRange(
                new AssetStatusChange { AssetId = units[0], FromStatus = AssetStatus.InService, ToStatus = AssetStatus.UnderRepair, Reason = "Hydraulic ram weeping", At = now.AddDays(-24), By = adminId },
                new AssetStatusChange { AssetId = units[0], FromStatus = AssetStatus.UnderRepair, ToStatus = AssetStatus.InService, Reason = "Ram resealed", At = now.AddDays(-20), By = adminId });
            added++;

            var day = BranchRules.LocalDate(now, branch.TimeZoneId).AddDays(BookedDaysAhead);
            var start = BranchTime.ToInstant(day.ToDateTime(new TimeOnly(8, 0)), branch.TimeZoneId)!.Value;
            // The seed runs in one transaction, so the block is written here rather than through
            // IAvailabilityService.BlockAsync, which opens its own. The unit has no live booking.
            var end = start.AddDays(2);
            var busy = await db.Bookings().Live(now).Overlapping(start, end)
                .Where(b => units.Contains(b.AssetId)).Select(b => b.AssetId).ToListAsync(ct);
            var free = units.Skip(1).Where(id => !busy.Contains(id)).Take(1).ToList();
            foreach (var unit in free)
            {
                var group = Guid.NewGuid();
                db.Bookings().Add(new Booking
                {
                    GroupId = group,
                    AssetId = unit,
                    Kind = BookingKind.Maintenance,
                    Purpose = BookingPurpose.Repair,
                    StartAt = start,
                    EndAt = end,
                    BlockedUntil = end,
                    Note = "Repair: annual refit",
                });
                db.Repairs().Add(new Repair
                {
                    AssetId = unit,
                    Description = "Annual refit",
                    OpenedAt = now,
                    OpenedBy = adminId,
                    Status = RepairStatus.Scheduled,
                    ScheduledStartAt = start,
                    ScheduledDays = 2,
                    BlockGroupId = group,
                    Repairer = "Coast Hydraulics",
                });
                added++;
            }

            await db.SaveChangesAsync(ct);
        }

        return added;
    }

    private static Repair Closed(int assetId, DateTimeOffset now, int by)
    {
        List<RepairLine> lines =
        [
            new(RepairLineKind.Part, "Seal kit", 1m, 86.50m),
            new(RepairLineKind.Labour, "Strip and reseal the ram", 3m, 95m),
        ];
        return new Repair
        {
            AssetId = assetId,
            Description = "Hydraulic ram weeping",
            OpenedAt = now.AddDays(-24),
            OpenedBy = by,
            Status = RepairStatus.Closed,
            Outcome = RepairOutcome.Repaired,
            Lines = RepairLine.Write(lines),
            Cost = lines.Sum(l => l.Amount),
            ClosedAt = now.AddDays(-20),
            ClosedBy = by,
            ClosingNote = "Ram resealed",
            Repairer = "Coast Hydraulics",
            RepairerReference = "CH-1042",
        };
    }
}
