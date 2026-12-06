using System.ComponentModel;
using System.Security.Claims;
using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Infrastructure.Errors;
using RentalMimic.Api.Infrastructure.Security;
using RentalMimic.Api.Infrastructure.Validation;

namespace RentalMimic.Api.Modules.Branches;

/// <summary>A branch's week. Days that are not listed are closed.</summary>
public sealed record WeekHours(IReadOnlyList<DayHours> Days);

public sealed record ClosureRequest(DateOnly Date, string Reason);

public sealed record ClosureResponse(int Id, int BranchId, DateOnly Date, string Reason);

/// <summary>What a region-wide closure did: the closures added, and the branches already closed that day.</summary>
public sealed record RegionClosureResponse(IReadOnlyList<ClosureResponse> Added, IReadOnlyList<int> SkippedBranchIds);

public sealed class WeekHoursValidator : AbstractValidator<WeekHours>
{
    public WeekHoursValidator()
    {
        RuleFor(w => w.Days)
            .Must(days => days.Select(d => d.DayOfWeek).Distinct().Count() == days.Count)
            .WithMessage("List each day at most once.");
        RuleForEach(w => w.Days).ChildRules(day =>
        {
            day.RuleFor(d => d.DayOfWeek).IsInEnum().WithMessage("Choose a day of the week.");
            day.RuleFor(d => d.OpensAt).Must(BranchRules.IsWholeMinute).WithMessage("Use whole minutes.");
            day.RuleFor(d => d.ClosesAt).Must(BranchRules.IsWholeMinute).WithMessage("Use whole minutes.")
                .GreaterThan(d => d.OpensAt).WithMessage("Closing time must be after opening time.");
        });
    }
}

public sealed class ClosureRequestValidator : AbstractValidator<ClosureRequest>
{
    public ClosureRequestValidator()
    {
        RuleFor(c => c.Reason).NotEmpty().WithMessage("Enter a reason.")
            .MaximumLength(200).WithMessage("Use at most 200 characters.");
    }
}

public static class ScheduleEndpoints
{
    public static RouteGroupBuilder MapBranchSchedules(this RouteGroupBuilder api)
    {
        var branch = api.MapGroup("/branches/{id:int}").WithTags("Branches");

        branch.MapGet("/opening-hours", GetOpeningHoursAsync).WithName("GetOpeningHours").ProducesProblem(StatusCodes.Status404NotFound);
        branch.MapPut("/opening-hours", ReplaceOpeningHoursAsync)
            .WithName("ReplaceOpeningHours")
            .WithValidation<WeekHours>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        branch.MapGet("/closures", ListClosuresAsync).WithName("ListClosures").ProducesProblem(StatusCodes.Status404NotFound);
        branch.MapPost("/closures", AddClosureAsync)
            .WithName("AddClosure")
            .WithValidation<ClosureRequest>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);
        branch.MapDelete("/closures/{closureId:int}", DeleteClosureAsync)
            .WithName("DeleteClosure")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        branch.MapGet("/calendar", GetCalendarAsync).WithName("GetBranchCalendar").ProducesProblem(StatusCodes.Status404NotFound);

        api.MapPost("/regions/{id:int}/closures", AddRegionClosureAsync)
            .WithTags("Regions")
            .WithName("AddRegionClosure")
            .WithValidation<ClosureRequest>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        return api;
    }

    private static async Task<Results<Ok<WeekHours>, ProblemHttpResult>> GetOpeningHoursAsync(
        int id, AppDbContext db, CancellationToken ct)
    {
        if (!await db.Branches().AnyAsync(b => b.Id == id, ct))
        {
            return BranchNotFound();
        }

        var days = await db.OpeningHours().Where(h => h.BranchId == id).ToListAsync(ct);
        return TypedResults.Ok(ToWeek(days));
    }

    /// <summary>Replaces the whole week: listed days get these hours, other days become closed.</summary>
    private static async Task<Results<Ok<WeekHours>, ProblemHttpResult>> ReplaceOpeningHoursAsync(
        int id, WeekHours request, AppDbContext db, IAuthorizationService authorization, ClaimsPrincipal user, CancellationToken ct)
    {
        var branch = await db.Branches().Include(b => b.OpeningHours).SingleOrDefaultAsync(b => b.Id == id, ct);
        if (branch is null)
        {
            return BranchNotFound();
        }

        if (!await authorization.IsAllowedAsync(user, new BranchRef(branch.Id, branch.RegionId), Policies.ManageBranch))
        {
            return ApiProblem.Forbidden("Only an admin or the branch's region manager can change its hours.");
        }

        var wanted = request.Days.ToDictionary(d => d.DayOfWeek);
        foreach (var existing in branch.OpeningHours.ToList())
        {
            if (wanted.Remove(existing.DayOfWeek, out var day))
            {
                existing.OpensAt = day.OpensAt;
                existing.ClosesAt = day.ClosesAt;
            }
            else
            {
                branch.OpeningHours.Remove(existing);
            }
        }

        foreach (var day in wanted.Values)
        {
            branch.OpeningHours.Add(new BranchOpeningHours { DayOfWeek = day.DayOfWeek, OpensAt = day.OpensAt, ClosesAt = day.ClosesAt });
        }

        await db.SaveChangesAsync(ct);
        return TypedResults.Ok(ToWeek(branch.OpeningHours));
    }

    /// <summary>The branch's closures by date, optionally from and to a date (inclusive).</summary>
    private static async Task<Results<Ok<List<ClosureResponse>>, ProblemHttpResult>> ListClosuresAsync(
        int id,
        [Description("First date, inclusive (yyyy-MM-dd).")] DateOnly? from,
        [Description("Last date, inclusive (yyyy-MM-dd).")] DateOnly? to,
        AppDbContext db,
        CancellationToken ct)
    {
        if (!await db.Branches().AnyAsync(b => b.Id == id, ct))
        {
            return BranchNotFound();
        }

        var query = db.Closures().Where(c => c.BranchId == id);
        if (from is { } start)
        {
            query = query.Where(c => c.Date >= start);
        }

        if (to is { } end)
        {
            query = query.Where(c => c.Date <= end);
        }

        return TypedResults.Ok(await query
            .OrderBy(c => c.Date)
            .Select(c => new ClosureResponse(c.Id, c.BranchId, c.Date, c.Reason))
            .ToListAsync(ct));
    }

    private static async Task<Results<Created<ClosureResponse>, ProblemHttpResult, ValidationProblem>> AddClosureAsync(
        int id, ClosureRequest request, AppDbContext db, IAuthorizationService authorization, ClaimsPrincipal user, CancellationToken ct)
    {
        var branch = await db.Branches().SingleOrDefaultAsync(b => b.Id == id, ct);
        if (branch is null)
        {
            return BranchNotFound();
        }

        if (!await authorization.IsAllowedAsync(user, new BranchRef(branch.Id, branch.RegionId), Policies.ManageBranch))
        {
            return ApiProblem.Forbidden("Only an admin or the branch's region manager can add closures.");
        }

        if (await db.Closures().AnyAsync(c => c.BranchId == id && c.Date == request.Date, ct))
        {
            return AlreadyClosed(branch.Code, request.Date);
        }

        var closure = new BranchClosure { BranchId = id, Date = request.Date, Reason = request.Reason.Trim() };
        db.Add(closure);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException exception) when (DbErrors.IsUniqueViolation(exception))
        {
            return AlreadyClosed(branch.Code, request.Date);
        }

        return TypedResults.Created(
            $"/api/branches/{id}/closures?from={request.Date:yyyy-MM-dd}&to={request.Date:yyyy-MM-dd}",
            new ClosureResponse(closure.Id, id, closure.Date, closure.Reason));
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> DeleteClosureAsync(
        int id, int closureId, AppDbContext db, IAuthorizationService authorization, ClaimsPrincipal user, CancellationToken ct)
    {
        var branch = await db.Branches().SingleOrDefaultAsync(b => b.Id == id, ct);
        if (branch is null)
        {
            return BranchNotFound();
        }

        if (!await authorization.IsAllowedAsync(user, new BranchRef(branch.Id, branch.RegionId), Policies.ManageBranch))
        {
            return ApiProblem.Forbidden("Only an admin or the branch's region manager can remove closures.");
        }

        var closure = await db.Closures().SingleOrDefaultAsync(c => c.Id == closureId && c.BranchId == id, ct);
        if (closure is null)
        {
            return ApiProblem.NotFound("The closure");
        }

        db.Remove(closure);
        await db.SaveChangesAsync(ct);
        return TypedResults.NoContent();
    }

    /// <summary>Every date from <c>from</c> to <c>to</c> (inclusive, at most a year): open with hours, or closed.</summary>
    private static async Task<Results<Ok<IReadOnlyList<CalendarDay>>, ProblemHttpResult, ValidationProblem>> GetCalendarAsync(
        int id,
        [Description("First date, inclusive (yyyy-MM-dd).")] DateOnly from,
        [Description("Last date, inclusive (yyyy-MM-dd); at most 366 days from the first.")] DateOnly to,
        IBranchCalendar calendar,
        CancellationToken ct)
    {
        if (to < from)
        {
            return ApiProblem.Validation("to", "The end date must not be before the start date.");
        }

        if (to.DayNumber - from.DayNumber + 1 > BranchRules.MaxCalendarDays)
        {
            return ApiProblem.Validation("to", $"Ask for at most {BranchRules.MaxCalendarDays} days.");
        }

        var days = await calendar.GetAsync(id, from, to, ct);
        return days is null ? BranchNotFound() : TypedResults.Ok(days);
    }

    /// <summary>
    /// Adds the closure to every branch in the region, for a public holiday. Branches already
    /// closed that day keep their closure and are listed as skipped.
    /// </summary>
    private static async Task<Results<Ok<RegionClosureResponse>, ProblemHttpResult>> AddRegionClosureAsync(
        int id, ClosureRequest request, AppDbContext db, IAuthorizationService authorization, ClaimsPrincipal user, CancellationToken ct)
    {
        if (!await db.Regions().AnyAsync(r => r.Id == id, ct))
        {
            return ApiProblem.NotFound("The region");
        }

        if (!await authorization.IsAllowedAsync(user, new RegionRef(id), Policies.ManageRegion))
        {
            return ApiProblem.Forbidden("Only an admin or the region's manager can close its branches.");
        }

        var branches = await db.Branches()
            .Where(b => b.RegionId == id)
            .OrderBy(b => b.Code)
            .Select(b => new { b.Id, Closed = b.Closures.Any(c => c.Date == request.Date) })
            .ToListAsync(ct);
        var added = branches
            .Where(b => !b.Closed)
            .Select(b => new BranchClosure { BranchId = b.Id, Date = request.Date, Reason = request.Reason.Trim() })
            .ToList();
        db.AddRange(added);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException exception) when (DbErrors.IsUniqueViolation(exception))
        {
            return ApiProblem.Conflict(
                ErrorCodes.Conflict,
                "Another change added closures for this date at the same time.",
                "Try again.");
        }

        return TypedResults.Ok(new RegionClosureResponse(
            added.Select(c => new ClosureResponse(c.Id, c.BranchId, c.Date, c.Reason)).ToList(),
            branches.Where(b => b.Closed).Select(b => b.Id).ToList()));
    }

    private static WeekHours ToWeek(IEnumerable<BranchOpeningHours> days) =>
        new(days
            .OrderBy(d => BranchCalendar.WeekOrder(d.DayOfWeek))
            .Select(d => new DayHours(d.DayOfWeek, d.OpensAt, d.ClosesAt))
            .ToList());

    private static ProblemHttpResult BranchNotFound() => ApiProblem.NotFound("The branch");

    private static ValidationProblem AlreadyClosed(string branchCode, DateOnly date) =>
        ApiProblem.Validation("date", $"{branchCode} is already closed on {date:yyyy-MM-dd}.");
}
