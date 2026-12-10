using System.ComponentModel;
using System.Security.Claims;
using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Infrastructure.Errors;
using RentalMimic.Api.Infrastructure.Idempotency;
using RentalMimic.Api.Infrastructure.Security;
using RentalMimic.Api.Infrastructure.Validation;
using RentalMimic.Api.Modules.Branches;
using RentalMimic.Api.Modules.Catalogue;

namespace RentalMimic.Api.Modules.Availability;

/// <summary>Why a unit that is due cannot be serviced now.</summary>
public enum ServiceBlock
{
    UnderRepair,
    OnRent,
}

/// <summary>A unit due for service, or about to be (M19).</summary>
public sealed record ServiceDueItem(
    int AssetId,
    string AssetTag,
    int ProductId,
    string ProductName,
    DateOnly LastService,
    DateOnly DueOn,
    int DaysOverdue,
    int ServiceMinutes,
    DateTimeOffset? ScheduledAt,
    ServiceBlock? Unavailable);

/// <summary>A service of one unit over a branch-local period without an offset; the note is optional.</summary>
public sealed record BookServiceRequest(DateTime StartAt, DateTime EndAt, string? Note = null);

public sealed class BookServiceRequestValidator : AbstractValidator<BookServiceRequest>
{
    public BookServiceRequestValidator()
    {
        RuleFor(s => s.StartAt).Must(BranchTime.IsLocalMinute).WithMessage(HoldRules.LocalTimeMessage);
        RuleFor(s => s.EndAt).Must(BranchTime.IsLocalMinute).WithMessage(HoldRules.LocalTimeMessage)
            .GreaterThan(s => s.StartAt).WithMessage("End after the start.")
            .Must((s, end) => end - s.StartAt <= TimeSpan.FromDays(HoldRules.MaxDays))
            .WithMessage($"Cover at most {HoldRules.MaxDays} days.");
        RuleFor(s => s.Note).MaximumLength(BookingConfiguration.MaxNoteLength)
            .WithMessage($"Use at most {BookingConfiguration.MaxNoteLength} characters.");
    }
}

public static class ServiceEndpoints
{
    public const int MaxWithinDays = 60;
    public const int DefaultWithinDays = 14;
    public const string DefaultNote = "Scheduled service";

    public static RouteGroupBuilder MapServices(this RouteGroupBuilder api)
    {
        api.MapGet("/branches/{id:int}/service-due", ListDueAsync)
            .WithTags("Availability")
            .WithName("ListServiceDue")
            .ProducesProblem(StatusCodes.Status404NotFound);
        api.MapPost("/assets/{id:int}/service", BookAsync)
            .WithTags("Availability")
            .WithName("BookService")
            .WithValidation<BookServiceRequest>()
            .WithIdempotency<BookServiceRequest>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);
        return api;
    }

    /// <summary>
    /// Units of the branch that are due for service now or within <c>within</c> days, most overdue
    /// first. A unit with a service already booked from now on is listed with when it starts.
    /// Whoever may work at the branch may read it.
    /// </summary>
    private static async Task<Results<Ok<List<ServiceDueItem>>, ProblemHttpResult, ValidationProblem>> ListDueAsync(
        int id,
        [Description("Days ahead to include, 0 to 60, default 14.")] int? within,
        AppDbContext db,
        IAuthorizationService authorization,
        ClaimsPrincipal user,
        TimeProvider time,
        CancellationToken ct)
    {
        var ahead = within ?? DefaultWithinDays;
        if (ahead is < 0 or > MaxWithinDays)
        {
            return ApiProblem.Validation("within", $"Use 0 to {MaxWithinDays} days.");
        }

        var branch = await db.Set<Branch>().AsNoTracking().SingleOrDefaultAsync(b => b.Id == id, ct);
        if (branch is null || !await authorization.IsAllowedAsync(user, new BranchRef(branch.Id, branch.RegionId), Policies.WorkAtBranch))
        {
            return ApiProblem.NotFound("The branch");
        }

        var now = time.GetUtcNow();
        var today = DateOnly.FromDateTime(BranchTime.AtBranch(now, branch.TimeZoneId).DateTime);
        var units = await (
            from a in db.Assets().AsNoTracking()
            join p in db.Products().AsNoTracking() on a.ProductId equals p.Id
            where a.BranchId == id && a.Status != AssetStatus.Retired && p.ServiceIntervalDays != null
            select new { a.Id, a.AssetTag, a.Status, a.AcquiredOn, ProductId = p.Id, ProductName = p.Name, p.ServiceIntervalDays, p.ServiceMinutes }).ToListAsync(ct);
        var ids = units.Select(u => u.Id).ToList();
        var services = await db.Bookings().AsNoTracking()
            .Where(b => ids.Contains(b.AssetId) && b.Kind == BookingKind.Maintenance && b.Purpose == BookingPurpose.Service && b.Status == BookingStatus.Active)
            .Select(b => new { b.AssetId, b.StartAt, b.EndAt })
            .ToListAsync(ct);
        var onRent = (await db.Bookings().AsNoTracking()
            .Where(b => ids.Contains(b.AssetId) && b.Kind == BookingKind.Order && b.Status == BookingStatus.Active && b.StartAt <= now && b.BlockedUntil > now)
            .Select(b => b.AssetId)
            .ToListAsync(ct)).ToHashSet();

        var items = new List<ServiceDueItem>();
        foreach (var unit in units)
        {
            var mine = services.Where(s => s.AssetId == unit.Id).ToList();
            var finished = mine.Where(s => s.EndAt <= now).Select(s => DateOnly.FromDateTime(BranchTime.AtBranch(s.EndAt, branch.TimeZoneId).DateTime));
            var status = ServiceDueCalculator.Of(unit.AcquiredOn, unit.ServiceIntervalDays, finished);
            if (status.DueOn is not { } due || due > today.AddDays(ahead))
            {
                continue;
            }

            var scheduled = mine.Where(s => s.EndAt > now).OrderBy(s => s.StartAt).Select(s => (DateTimeOffset?)s.StartAt).FirstOrDefault();
            ServiceBlock? blocked = unit.Status == AssetStatus.UnderRepair ? ServiceBlock.UnderRepair : onRent.Contains(unit.Id) ? ServiceBlock.OnRent : null;
            items.Add(new ServiceDueItem(
                unit.Id,
                unit.AssetTag,
                unit.ProductId,
                unit.ProductName,
                status.LastService,
                due,
                today.DayNumber - due.DayNumber,
                unit.ServiceMinutes,
                scheduled is { } at ? BranchTime.AtBranch(at, branch.TimeZoneId) : null,
                blocked));
        }

        return TypedResults.Ok(items.OrderBy(i => i.DueOn).ThenBy(i => i.AssetTag, StringComparer.Ordinal).ToList());
    }

    /// <summary>
    /// Books a service of one unit as a maintenance block with the purpose Service. Admins and the
    /// region manager of the unit's branch may. A unit under repair is refused; a period that
    /// conflicts with a live booking, an order on rent included, answers 409 <c>CONFLICT</c>.
    /// </summary>
    private static async Task<Results<Created<MaintenanceResponse>, ProblemHttpResult, ValidationProblem>> BookAsync(
        int id,
        BookServiceRequest request,
        AppDbContext db,
        IAvailabilityService availability,
        IAuthorizationService authorization,
        ClaimsPrincipal user,
        TimeProvider time,
        CancellationToken ct)
    {
        var unit = await (
            from a in db.Assets().AsNoTracking()
            join b in db.Set<Branch>().AsNoTracking() on a.BranchId equals b.Id
            where a.Id == id
            select new { a.Id, a.AssetTag, a.Status, BranchId = b.Id, b.RegionId, b.TimeZoneId }).SingleOrDefaultAsync(ct);
        if (unit is null)
        {
            return ApiProblem.NotFound("The asset");
        }

        if (!await authorization.IsAllowedAsync(user, new BranchRef(unit.BranchId, unit.RegionId), Policies.ManageBranch))
        {
            return ApiProblem.Forbidden("Only an admin or the region manager of the asset's branch can book a service.");
        }

        if (unit.Status != AssetStatus.InService)
        {
            return ApiProblem.Validation("assetId", $"{unit.AssetTag} is {unit.Status}, so it cannot be serviced now.");
        }

        var (period, errors) = await BookingPeriod.CheckAsync(
            unit.BranchId, unit.TimeZoneId, request.StartAt, request.EndAt, PeriodFields.Booking, time.GetUtcNow(), calendar: null, ct);
        if (period is null)
        {
            return ApiProblem.Validation(errors);
        }

        var note = string.IsNullOrWhiteSpace(request.Note) ? DefaultNote : request.Note.Trim();
        var result = await availability.BlockAsync(
            new BlockRequest([unit.Id], period.Value.StartAt, period.Value.EndAt, note, BookingPurpose.Service), ct);
        return result switch
        {
            BlockResult.Blocked blocked => TypedResults.Created(
                (string?)null,
                new MaintenanceResponse(
                    blocked.GroupId,
                    unit.BranchId,
                    BranchTime.AtBranch(period.Value.StartAt, unit.TimeZoneId),
                    BranchTime.AtBranch(period.Value.EndAt, unit.TimeZoneId),
                    note,
                    [.. blocked.Assets.Select(a => new BookedAsset(a.AssetId, a.AssetTag))])),
            BlockResult.Busy busy => ApiProblem.Conflict(
                ErrorCodes.Conflict,
                "The unit is booked in this period.",
                $"Booked: {string.Join(", ", busy.AssetTags)}."),
            _ => throw new InvalidOperationException("Unknown block result."),
        };
    }
}
