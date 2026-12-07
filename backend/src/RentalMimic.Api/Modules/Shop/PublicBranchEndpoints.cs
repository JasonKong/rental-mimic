using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Infrastructure.Errors;
using RentalMimic.Api.Modules.Branches;

namespace RentalMimic.Api.Modules.Shop;

/// <summary>A branch in the storefront's list: where it is and how to call it.</summary>
public sealed record PublicBranchSummary(
    string Slug, string Name, string Region, string AddressLine, string City, string Postcode, string Phone);

/// <summary>The hours of one weekday at a branch, on the branch's clock.</summary>
public sealed record PublicOpeningHours(DayOfWeek DayOfWeek, TimeOnly OpensAt, TimeOnly ClosesAt);

/// <summary>A date a branch is closed, and why.</summary>
public sealed record PublicClosure(DateOnly Date, string Reason);

/// <summary>
/// A branch's page on the storefront: where it is, its weekly hours from Monday to Sunday (a day
/// without hours is closed), and its closures in the next eight weeks, from today at the branch.
/// </summary>
public sealed record PublicBranch(
    string Slug,
    string Name,
    string Region,
    string AddressLine,
    string City,
    string Postcode,
    string Phone,
    IReadOnlyList<PublicOpeningHours> OpeningHours,
    IReadOnlyList<PublicClosure> Closures);

/// <summary>Which dates a branch's page lists closures for. Pure apart from the time zone data.</summary>
public static class PublicBranchDates
{
    public const int ClosureWeeks = 8;

    /// <summary>
    /// From today at the branch, which may not be today in UTC, to the last day of the eighth
    /// week, inclusive.
    /// </summary>
    public static (DateOnly From, DateOnly To) ClosureWindow(DateTimeOffset now, string timeZoneId)
    {
        var today = DateOnly.FromDateTime(BranchTime.AtBranch(now, timeZoneId).DateTime);
        return (today, today.AddDays(ClosureWeeks * 7 - 1));
    }
}

/// <summary>The active branches as a visitor sees them (M11): no codes, ids, audit fields or row versions.</summary>
public static class PublicBranchEndpoints
{
    public static RouteGroupBuilder MapPublicBranches(this RouteGroupBuilder publicApi)
    {
        publicApi.MapGet("/branches", ListBranchesAsync).WithName("ListPublicBranches");
        publicApi.MapGet("/branches/{slug}", GetBranchAsync)
            .WithName("GetPublicBranch")
            .ProducesProblem(StatusCodes.Status404NotFound);
        return publicApi;
    }

    /// <summary>The active branches by region, then by name.</summary>
    private static async Task<Ok<List<PublicBranchSummary>>> ListBranchesAsync(AppDbContext db, CancellationToken ct) =>
        TypedResults.Ok(await db.Branches().AsNoTracking()
            .Where(b => b.IsActive)
            .OrderBy(b => b.Region.Name).ThenBy(b => b.Name).ThenBy(b => b.Id)
            .Select(b => new PublicBranchSummary(b.Slug, b.Name, b.Region.Name, b.AddressLine, b.City, b.Postcode, b.Phone))
            .ToListAsync(ct));

    private static async Task<Results<Ok<PublicBranch>, ProblemHttpResult>> GetBranchAsync(
        string slug, AppDbContext db, TimeProvider time, CancellationToken ct)
    {
        var branch = await db.Branches().AsNoTracking()
            .Where(b => b.Slug == slug && b.IsActive)
            .Select(b => new
            {
                b.Id,
                b.Slug,
                b.Name,
                Region = b.Region.Name,
                b.AddressLine,
                b.City,
                b.Postcode,
                b.Phone,
                b.TimeZoneId,
            })
            .SingleOrDefaultAsync(ct);
        if (branch is null)
        {
            return ApiProblem.NotFound("The branch");
        }

        var hours = await db.OpeningHours().AsNoTracking()
            .Where(h => h.BranchId == branch.Id)
            .Select(h => new PublicOpeningHours(h.DayOfWeek, h.OpensAt, h.ClosesAt))
            .ToListAsync(ct);
        var (from, to) = PublicBranchDates.ClosureWindow(time.GetUtcNow(), branch.TimeZoneId);
        var closures = await db.Closures().AsNoTracking()
            .Where(c => c.BranchId == branch.Id && c.Date >= from && c.Date <= to)
            .OrderBy(c => c.Date)
            .Select(c => new PublicClosure(c.Date, c.Reason))
            .ToListAsync(ct);

        return TypedResults.Ok(new PublicBranch(
            branch.Slug,
            branch.Name,
            branch.Region,
            branch.AddressLine,
            branch.City,
            branch.Postcode,
            branch.Phone,
            [.. hours.OrderBy(h => BranchCalendar.WeekOrder(h.DayOfWeek))],
            closures));
    }
}
