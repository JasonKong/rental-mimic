using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Infrastructure.Errors;
using RentalMimic.Api.Infrastructure.Security;
using RentalMimic.Api.Modules.Branches;
using RentalMimic.Api.Modules.Pricing;

namespace RentalMimic.Api.Modules.Reports;

/// <summary>A branch a report reads, with the region's currency.</summary>
public sealed record ReportBranch(int Id, string Code, string Name, string TimeZoneId, Currency Currency);

/// <summary>The most days a report may cover.</summary>
public static class ReportLimits
{
    public const int MaxDays = 366;
}

/// <summary>
/// Who may read reports and which branches they cover (M17): admins every branch, region managers
/// their region's; staff are refused (403). A <c>branchId</c> outside that is 404, as everywhere.
/// </summary>
internal static class ReportScope
{
    public static async Task<(IReadOnlyList<ReportBranch>? Branches, IResult? Problem)> BranchesAsync(
        AppDbContext db, ClaimsPrincipal principal, int? branchId, CancellationToken ct)
    {
        var user = UserScope.From(principal);
        if (user is null || user.Role is not (UserRole.Admin or UserRole.RegionManager))
        {
            return (null, ApiProblem.Forbidden("Reports are for region managers and admins."));
        }

        var branches = db.Set<Branch>().AsNoTracking()
            .Where(b => user.Role == UserRole.Admin || b.RegionId == user.RegionId);
        if (branchId is { } id)
        {
            branches = branches.Where(b => b.Id == id);
        }

        var list = await branches
            .OrderBy(b => b.Code)
            .Select(b => new ReportBranch(b.Id, b.Code, b.Name, b.TimeZoneId, b.Region.Currency))
            .ToListAsync(ct);
        return branchId is not null && list.Count == 0
            ? (null, ApiProblem.NotFound("The branch"))
            : (list, null);
    }

    /// <summary>A period of whole days: both dates are needed, in order, and at most a year and a day.</summary>
    public static ValidationProblem? CheckPeriod(DateOnly? from, DateOnly? to)
    {
        var errors = new Dictionary<string, string[]>();
        if (from is null)
        {
            errors["from"] = ["Give the first date, as yyyy-MM-dd."];
        }

        if (to is null)
        {
            errors["to"] = ["Give the last date, as yyyy-MM-dd."];
        }

        if (from is { } start && to is { } end)
        {
            if (end < start)
            {
                errors["to"] = ["End on or after the start."];
            }
            else if (end.DayNumber - start.DayNumber + 1 > ReportLimits.MaxDays)
            {
                errors["to"] = [$"A report covers at most {ReportLimits.MaxDays} days."];
            }
        }

        return errors.Count == 0 ? null : ApiProblem.Validation(errors);
    }

    /// <summary>The period from local midnight of the first date to local midnight after the last, at the branch.</summary>
    public static Span PeriodAt(ReportBranch branch, DateOnly from, DateOnly to)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(branch.TimeZoneId);
        return new Span(StartOfDay(zone, from), StartOfDay(zone, to.AddDays(1)));
    }

    private static DateTimeOffset StartOfDay(TimeZoneInfo zone, DateOnly date)
    {
        var local = date.ToDateTime(TimeOnly.MinValue);
        if (zone.IsInvalidTime(local))
        {
            local = local.AddHours(1);
        }

        return new DateTimeOffset(local, zone.GetUtcOffset(local));
    }
}
