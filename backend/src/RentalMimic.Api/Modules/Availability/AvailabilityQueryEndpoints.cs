using System.ComponentModel;
using System.Globalization;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Infrastructure.Errors;
using RentalMimic.Api.Infrastructure.Http;
using RentalMimic.Api.Modules.Branches;
using RentalMimic.Api.Modules.Catalogue;

namespace RentalMimic.Api.Modules.Availability;

/// <summary>One product at one branch over a period: units in service, units free, and which.</summary>
public sealed record AvailabilityResponse(
    int BranchId, int ProductId, DateTimeOffset From, DateTimeOffset To, int InService, int Free, IReadOnlyList<int> FreeAssetIds);

public sealed record ProductAvailability(int ProductId, string Sku, string Name, int InService, int Free);

public sealed record BranchAvailability(int BranchId, string Code, string Name, int InService, int Free);

/// <summary>One date: whether the branch is open, and on an open day how many units are free for all of its hours.</summary>
public sealed record CalendarDayAvailability(
    DateOnly Date, bool IsOpen, TimeOnly? OpensAt, TimeOnly? ClosesAt, string? ClosureReason, int? Free);

public sealed record AvailabilityCalendarResponse(
    int BranchId, int ProductId, string Month, int InService, IReadOnlyList<CalendarDayAvailability> Days);

public sealed record TimelineBooking(
    int Id,
    Guid GroupId,
    BookingKind Kind,
    DateTimeOffset StartAt,
    DateTimeOffset EndAt,
    DateTimeOffset BlockedUntil,
    DateTimeOffset? ExpiresAt,
    string? Note);

public sealed record TimelineAsset(int AssetId, string AssetTag, AssetStatus Status, IReadOnlyList<TimelineBooking> Bookings);

public sealed record TimelineResponse(
    int BranchId, int ProductId, DateTimeOffset From, DateTimeOffset To, int TurnaroundMinutes, IReadOnlyList<TimelineAsset> Assets);

/// <summary>
/// Read-only availability, open to every signed-in user. A unit is free for a period when it is in
/// service at the branch and no live booking conflicts with the period plus the product's
/// turnaround, as allocation decides. Periods are branch-local, without an offset; the past is allowed.
/// </summary>
public static class AvailabilityQueryEndpoints
{
    public const int MaxTimelineDays = 31;

    private const string FromDescription = "The start, in the branch's local time without an offset, such as 2027-03-01T08:00.";
    private const string ToDescription = "The end, in the branch's local time without an offset.";

    private sealed record BranchInfo(int Id, int RegionId, string TimeZoneId);

    public static RouteGroupBuilder MapAvailabilityQueries(this RouteGroupBuilder api)
    {
        var availability = api.MapGroup("/availability").WithTags("Availability");
        availability.MapGet("", GetAsync).WithName("GetAvailability");
        availability.MapGet("/search", SearchAsync).WithName("SearchAvailability");
        availability.MapGet("/nearby", NearbyAsync).WithName("GetNearbyAvailability");
        availability.MapGet("/calendar", CalendarAsync).WithName("GetAvailabilityCalendar");
        availability.MapGet("/timeline", TimelineAsync).WithName("GetAvailabilityTimeline");
        return api;
    }

    /// <summary>Units in service and units free for one product at one branch, with the free asset IDs in tag order.</summary>
    private static async Task<Results<Ok<AvailabilityResponse>, ValidationProblem>> GetAsync(
        [Description("The branch.")] int branchId,
        [Description("The product.")] int productId,
        [Description(FromDescription)] DateTime from,
        [Description(ToDescription)] DateTime to,
        AppDbContext db,
        TimeProvider time,
        CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        var availability = await CountAsync(db, time.GetUtcNow(), new AvailabilityQuery(branchId, productId, from, to), errors, ct);
        return availability is null ? ApiProblem.Validation(errors) : TypedResults.Ok(availability);
    }

    /// <summary>
    /// The counts for <see cref="GetAsync"/> and <see cref="IAvailabilityService.CountAsync"/>: units
    /// in service, and those without a conflicting live booking other than the ignored ones; null
    /// when the query is not valid, with the reasons in <paramref name="errors"/>.
    /// </summary>
    internal static async Task<AvailabilityResponse?> CountAsync(
        AppDbContext db, DateTimeOffset now, AvailabilityQuery query, Dictionary<string, string[]> errors, CancellationToken ct)
    {
        var branch = await BranchAsync(db, query.BranchId, errors, ct);
        var turnaround = await TurnaroundAsync(db, query.ProductId, errors, ct);
        var period = branch is null ? null : Period(branch.TimeZoneId, query.From, query.To, HoldRules.MaxDays, errors);
        if (errors.Count > 0 || branch is null || turnaround is null || period is null)
        {
            return null;
        }

        var (start, end) = period.Value;
        var blockedUntil = BookingOverlap.BlockedUntil(end, turnaround.Value);
        var conflicting = db.Bookings().Live(now).Overlapping(start, blockedUntil);
        var ignored = query.IgnoredBookingIds;
        if (ignored.Count > 0)
        {
            conflicting = conflicting.Where(b => !ignored.Contains(b.Id));
        }

        var units = await db.Assets()
            .Where(a => a.ProductId == query.ProductId && a.BranchId == query.BranchId && a.Status == AssetStatus.InService)
            .OrderBy(a => a.AssetTag)
            .Select(a => new { a.Id, Free = !conflicting.Any(b => b.AssetId == a.Id) })
            .ToListAsync(ct);
        var free = units.Where(u => u.Free).Select(u => u.Id).ToList();
        return new AvailabilityResponse(
            query.BranchId,
            query.ProductId,
            BranchTime.AtBranch(start, branch.TimeZoneId),
            BranchTime.AtBranch(end, branch.TimeZoneId),
            units.Count,
            free.Count,
            free);
    }

    /// <summary>
    /// The free units of each product at a branch for a period, in one query: units in service
    /// without a conflicting live booking, by each product's own turnaround. Null when the branch
    /// or the period is not valid, with the reasons in <paramref name="errors"/>.
    /// </summary>
    internal static async Task<IReadOnlyDictionary<int, int>?> FreeCountsAsync(
        AppDbContext db, DateTimeOffset now, int branchId, IReadOnlyCollection<int> productIds, DateTime from, DateTime to,
        Dictionary<string, string[]> errors, CancellationToken ct)
    {
        var branch = await BranchAsync(db, branchId, errors, ct);
        var period = branch is null ? null : Period(branch.TimeZoneId, from, to, HoldRules.MaxDays, errors);
        if (errors.Count > 0 || period is null)
        {
            return null;
        }

        var (start, end) = period.Value;
        var ids = productIds.ToList();
        var live = db.Bookings().Live(now);
        var inService = db.Assets().Where(a => a.BranchId == branchId && a.Status == AssetStatus.InService);
        return await db.Products().AsNoTracking()
            .Where(p => ids.Contains(p.Id))
            .Select(p => new
            {
                p.Id,
                Free = inService.Count(a => a.ProductId == p.Id
                    && !live.Any(b => b.AssetId == a.Id && b.StartAt < end.AddMinutes(p.TurnaroundMinutes) && start < b.BlockedUntil)),
            })
            .ToDictionaryAsync(r => r.Id, r => r.Free, ct);
    }

    /// <summary>
    /// Active products with their free counts at the branch, by name, a page at a time, in one
    /// query. A top-level <c>categoryId</c> includes its subcategories.
    /// </summary>
    private static async Task<Results<Ok<PagedResult<ProductAvailability>>, ValidationProblem>> SearchAsync(
        [Description("The branch.")] int branchId,
        [Description("Only products in this category, or in its subcategories when it is a top-level category.")] int? categoryId,
        [Description("Part of a SKU or name; case does not matter.")] string? q,
        [Description(FromDescription)] DateTime from,
        [Description(ToDescription)] DateTime to,
        [Description("Page number, from 1. Values out of range are clamped.")] int? page,
        [Description("Items per page, 1 to 100, default 20. Values out of range are clamped.")] int? pageSize,
        AppDbContext db,
        TimeProvider time,
        CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        var branch = await BranchAsync(db, branchId, errors, ct);
        var period = branch is null ? null : Period(branch.TimeZoneId, from, to, HoldRules.MaxDays, errors);
        if (errors.Count > 0 || period is null)
        {
            return ApiProblem.Validation(errors);
        }

        var products = db.Products().AsNoTracking().Where(p => p.IsActive);
        if (categoryId is { } category)
        {
            var categoryIds = await db.Categories()
                .Where(c => c.Id == category || c.ParentId == category)
                .Select(c => c.Id)
                .ToListAsync(ct);
            products = products.Where(p => categoryIds.Contains(p.CategoryId));
        }

        if (!string.IsNullOrWhiteSpace(q))
        {
            var term = q.Trim();
            products = products.Where(p => p.Sku.Contains(term) || p.Name.Contains(term));
        }

        var (start, end) = period.Value;
        var live = db.Bookings().Live(time.GetUtcNow());
        var inService = db.Assets().Where(a => a.BranchId == branchId && a.Status == AssetStatus.InService);
        var rows = products
            .OrderBy(p => p.Name)
            .ThenBy(p => p.Sku)
            .Select(p => new ProductAvailability(
                p.Id,
                p.Sku,
                p.Name,
                inService.Count(a => a.ProductId == p.Id),
                inService.Count(a => a.ProductId == p.Id
                    && !live.Any(b => b.AssetId == a.Id && b.StartAt < end.AddMinutes(p.TurnaroundMinutes) && start < b.BlockedUntil))));
        return TypedResults.Ok(await rows.ToPagedResultAsync(page, pageSize, ct));
    }

    /// <summary>The other active branches of the branch's region, most free units first, for when the branch has none.</summary>
    private static async Task<Results<Ok<List<BranchAvailability>>, ValidationProblem>> NearbyAsync(
        [Description("The product.")] int productId,
        [Description("The branch the period is local to; it is left out of the answer.")] int branchId,
        [Description(FromDescription)] DateTime from,
        [Description(ToDescription)] DateTime to,
        AppDbContext db,
        TimeProvider time,
        CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        var branch = await BranchAsync(db, branchId, errors, ct);
        var turnaround = await TurnaroundAsync(db, productId, errors, ct);
        var period = branch is null ? null : Period(branch.TimeZoneId, from, to, HoldRules.MaxDays, errors);
        if (errors.Count > 0 || branch is null || turnaround is null || period is null)
        {
            return ApiProblem.Validation(errors);
        }

        var (start, end) = period.Value;
        var conflicting = db.Bookings().Live(time.GetUtcNow()).Overlapping(start, BookingOverlap.BlockedUntil(end, turnaround.Value));
        var units = db.Assets().Where(a => a.ProductId == productId && a.Status == AssetStatus.InService);
        var rows = await db.Set<Branch>()
            .Where(b => b.RegionId == branch.RegionId && b.Id != branchId && b.IsActive)
            .Select(b => new
            {
                b.Id,
                b.Code,
                b.Name,
                InService = units.Count(a => a.BranchId == b.Id),
                Free = units.Count(a => a.BranchId == b.Id && !conflicting.Any(x => x.AssetId == a.Id)),
            })
            .ToListAsync(ct);
        return TypedResults.Ok(rows
            .OrderByDescending(r => r.Free)
            .ThenBy(r => r.Name, StringComparer.Ordinal)
            .Select(r => new BranchAvailability(r.Id, r.Code, r.Name, r.InService, r.Free))
            .ToList());
    }

    /// <summary>
    /// Each date of a month at the branch: closed, or open with the units free from opening to
    /// closing. Units in service are counted as they are now.
    /// </summary>
    private static async Task<Results<Ok<AvailabilityCalendarResponse>, ValidationProblem>> CalendarAsync(
        [Description("The branch.")] int branchId,
        [Description("The product.")] int productId,
        [Description("The month, as yyyy-MM.")] string month,
        AppDbContext db,
        IBranchCalendar calendar,
        TimeProvider time,
        CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        var branch = await BranchAsync(db, branchId, errors, ct);
        var turnaround = await TurnaroundAsync(db, productId, errors, ct);
        if (!DateOnly.TryParseExact(month, "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.None, out var first)
            || first.Year is < 2000 or > 2100)
        {
            errors["month"] = ["Give the month as yyyy-MM, such as 2027-03."];
        }

        if (errors.Count > 0 || branch is null || turnaround is null)
        {
            return ApiProblem.Validation(errors);
        }

        var last = first.AddMonths(1).AddDays(-1);
        var days = await calendar.GetAsync(branchId, first, last, ct)
            ?? throw new InvalidOperationException($"Branch {branchId} has no calendar.");
        var assetIds = await db.Assets()
            .Where(a => a.ProductId == productId && a.BranchId == branchId && a.Status == AssetStatus.InService)
            .Select(a => a.Id)
            .ToListAsync(ct);

        // A day wider on each side than any offset, so every booking that touches the month is read.
        var windowStart = new DateTimeOffset(first.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero).AddDays(-1);
        var windowEnd = new DateTimeOffset(last.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero).AddDays(2).AddMinutes(turnaround.Value);
        var bookings = await db.Bookings()
            .Live(time.GetUtcNow())
            .Overlapping(windowStart, windowEnd)
            .Where(b => assetIds.Contains(b.AssetId))
            .Select(b => new { b.AssetId, b.StartAt, b.BlockedUntil })
            .ToListAsync(ct);

        int? FreeOn(CalendarDay day)
        {
            if (!day.IsOpen
                || BranchTime.ToInstant(day.Date.ToDateTime(day.OpensAt!.Value), branch.TimeZoneId) is not { } opens
                || BranchTime.ToInstant(day.Date.ToDateTime(day.ClosesAt!.Value), branch.TimeZoneId) is not { } closes)
            {
                return null;
            }

            var blocked = BookingOverlap.BlockedUntil(closes, turnaround.Value);
            return assetIds.Count(id => !bookings.Any(b =>
                b.AssetId == id && BookingOverlap.Conflicts(opens, blocked, b.StartAt, b.BlockedUntil)));
        }

        return TypedResults.Ok(new AvailabilityCalendarResponse(
            branchId,
            productId,
            first.ToString("yyyy-MM", CultureInfo.InvariantCulture),
            assetIds.Count,
            [.. days.Select(d => new CalendarDayAvailability(d.Date, d.IsOpen, d.OpensAt, d.ClosesAt, d.ClosureReason, FreeOn(d)))]));
    }

    /// <summary>
    /// The live bookings of each asset of a product at a branch that is not retired, by tag, for
    /// up to 31 days. A booking shows when it or its turnaround falls in the period.
    /// </summary>
    private static async Task<Results<Ok<TimelineResponse>, ValidationProblem>> TimelineAsync(
        [Description("The branch.")] int branchId,
        [Description("The product.")] int productId,
        [Description(FromDescription)] DateTime from,
        [Description(ToDescription)] DateTime to,
        AppDbContext db,
        TimeProvider time,
        CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        var branch = await BranchAsync(db, branchId, errors, ct);
        var turnaround = await TurnaroundAsync(db, productId, errors, ct);
        var period = branch is null ? null : Period(branch.TimeZoneId, from, to, MaxTimelineDays, errors);
        if (errors.Count > 0 || branch is null || turnaround is null || period is null)
        {
            return ApiProblem.Validation(errors);
        }

        var (start, end) = period.Value;
        var assets = await db.Assets()
            .Where(a => a.ProductId == productId && a.BranchId == branchId && a.Status != AssetStatus.Retired)
            .OrderBy(a => a.AssetTag)
            .Select(a => new { a.Id, a.AssetTag, a.Status })
            .ToListAsync(ct);
        var ids = assets.Select(a => a.Id).ToList();
        var bookings = await db.Bookings()
            .Live(time.GetUtcNow())
            .Overlapping(start, end)
            .Where(b => ids.Contains(b.AssetId))
            .OrderBy(b => b.StartAt)
            .ToListAsync(ct);

        DateTimeOffset AtBranch(DateTimeOffset instant) => BranchTime.AtBranch(instant, branch.TimeZoneId);
        return TypedResults.Ok(new TimelineResponse(
            branchId,
            productId,
            AtBranch(start),
            AtBranch(end),
            turnaround.Value,
            [
                .. assets.Select(a => new TimelineAsset(
                    a.Id,
                    a.AssetTag,
                    a.Status,
                    [
                        .. bookings.Where(b => b.AssetId == a.Id).Select(b => new TimelineBooking(
                            b.Id,
                            b.GroupId,
                            b.Kind,
                            AtBranch(b.StartAt),
                            AtBranch(b.EndAt),
                            AtBranch(b.BlockedUntil),
                            b.ExpiresAt is { } expiresAt ? AtBranch(expiresAt) : null,
                            b.Note)),
                    ])),
            ]));
    }

    private static async Task<BranchInfo?> BranchAsync(AppDbContext db, int branchId, Dictionary<string, string[]> errors, CancellationToken ct)
    {
        var branch = await db.Set<Branch>().AsNoTracking()
            .Where(b => b.Id == branchId)
            .Select(b => new BranchInfo(b.Id, b.RegionId, b.TimeZoneId))
            .SingleOrDefaultAsync(ct);
        if (branch is null)
        {
            errors["branchId"] = ["Choose a branch."];
        }

        return branch;
    }

    private static async Task<int?> TurnaroundAsync(AppDbContext db, int productId, Dictionary<string, string[]> errors, CancellationToken ct)
    {
        var turnaround = await db.Products()
            .Where(p => p.Id == productId)
            .Select(p => (int?)p.TurnaroundMinutes)
            .SingleOrDefaultAsync(ct);
        if (turnaround is null)
        {
            errors["productId"] = ["Choose a product."];
        }

        return turnaround;
    }

    /// <summary>A branch-local period for a query: whole minutes without an offset, times that exist, the end after the start.</summary>
    private static (DateTimeOffset From, DateTimeOffset To)? Period(
        string timeZoneId, DateTime from, DateTime to, int maxDays, Dictionary<string, string[]> errors)
    {
        var start = BranchTime.IsLocalMinute(from) ? BranchTime.ToInstant(from, timeZoneId) : null;
        var end = BranchTime.IsLocalMinute(to) ? BranchTime.ToInstant(to, timeZoneId) : null;
        if (!BranchTime.IsLocalMinute(from))
        {
            errors["from"] = [HoldRules.LocalTimeMessage];
        }
        else if (start is null)
        {
            errors["from"] = [HoldRules.SkippedTimeMessage];
        }

        if (!BranchTime.IsLocalMinute(to))
        {
            errors["to"] = [HoldRules.LocalTimeMessage];
        }
        else if (end is null)
        {
            errors["to"] = [HoldRules.SkippedTimeMessage];
        }
        else if (to <= from)
        {
            errors["to"] = ["End after the start."];
        }
        else if (to - from > TimeSpan.FromDays(maxDays))
        {
            errors["to"] = [$"Cover at most {maxDays} days."];
        }

        return errors.Count == 0 && start is not null && end is not null ? (start.Value, end.Value) : null;
    }
}
