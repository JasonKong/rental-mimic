using System.ComponentModel;
using System.Security.Claims;
using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Infrastructure.Errors;
using RentalMimic.Api.Infrastructure.Http;
using RentalMimic.Api.Infrastructure.OpenApi;
using RentalMimic.Api.Infrastructure.Security;
using RentalMimic.Api.Infrastructure.Validation;
using RentalMimic.Api.Modules.Availability;
using RentalMimic.Api.Modules.Branches;

namespace RentalMimic.Api.Modules.Catalogue;

/// <summary>A repair of one unit (M20), with times at its branch's offset and the days it has been open.</summary>
public sealed record RepairResponse(
    int Id,
    int AssetId,
    string AssetTag,
    int ProductId,
    string ProductName,
    int BranchId,
    int? OrderId,
    string Description,
    DateTimeOffset OpenedAt,
    string OpenedByName,
    RepairStatus Status,
    RepairOutcome? Outcome,
    decimal? Cost,
    Currency Currency,
    DateTimeOffset? ClosedAt,
    string? ClosedByName,
    string? ClosingNote,
    IReadOnlyList<RepairLine> Lines,
    string? Repairer,
    string? RepairerReference,
    int DaysOpen,
    DateTimeOffset? ScheduledStartAt,
    int? ScheduledDays,
    string Version);

public sealed record OpenRepairRequest(string Description);

/// <summary>A repair to start later (M22): from a branch-local time without an offset, for a number of days.</summary>
public sealed record ScheduleRepairRequest(
    string Description, DateTime StartAt, int Days, string? Repairer = null, string? RepairerReference = null);

public sealed class ScheduleRepairRequestValidator : AbstractValidator<ScheduleRepairRequest>
{
    public const int MaxDays = 60;

    public ScheduleRepairRequestValidator()
    {
        RuleFor(r => r.Description).ValidRepairText();
        RuleFor(r => r.StartAt).Must(BranchTime.IsLocalMinute).WithMessage(HoldRules.LocalTimeMessage);
        RuleFor(r => r.Days).InclusiveBetween(1, MaxDays).WithMessage($"Choose 1 to {MaxDays} days.");
        RuleFor(r => r.Repairer).MaximumLength(RepairConfiguration.MaxRepairerLength)
            .WithMessage($"Use at most {RepairConfiguration.MaxRepairerLength} characters.");
        RuleFor(r => r.RepairerReference).MaximumLength(RepairConfiguration.MaxRepairerLength)
            .WithMessage($"Use at most {RepairConfiguration.MaxRepairerLength} characters.");
    }
}

public sealed record UpdateRepairRequest(string Description, string? Repairer = null, string? RepairerReference = null);

/// <summary>How a repair ends. Give the cost as one amount, or as <c>lines</c> it is the sum of.</summary>
public sealed record CloseRepairRequest(RepairOutcome Outcome, decimal? Cost = null, string? Note = null, IReadOnlyList<RepairLine>? Lines = null);

public sealed class OpenRepairRequestValidator : AbstractValidator<OpenRepairRequest>
{
    public OpenRepairRequestValidator() => RuleFor(r => r.Description).ValidRepairText();
}

public sealed class UpdateRepairRequestValidator : AbstractValidator<UpdateRepairRequest>
{
    public UpdateRepairRequestValidator()
    {
        RuleFor(r => r.Description).ValidRepairText();
        RuleFor(r => r.Repairer).MaximumLength(RepairConfiguration.MaxRepairerLength)
            .WithMessage($"Use at most {RepairConfiguration.MaxRepairerLength} characters.");
        RuleFor(r => r.RepairerReference).MaximumLength(RepairConfiguration.MaxRepairerLength)
            .WithMessage($"Use at most {RepairConfiguration.MaxRepairerLength} characters.");
    }
}

public sealed class CloseRepairRequestValidator : AbstractValidator<CloseRepairRequest>
{
    public CloseRepairRequestValidator()
    {
        RuleFor(r => r.Outcome).IsInEnum().WithMessage("Choose Repaired or Retired.");
        RuleFor(r => r.Cost).InclusiveBetween(0m, RepairConfiguration.MaxCost)
            .WithMessage($"Use an amount from 0 to {RepairConfiguration.MaxCost:0}.")
            .Must(c => c is null || decimal.Round(c.Value, 2) == c.Value).WithMessage("Use at most two decimals.");
        RuleFor(r => r.Lines).Must(l => l is null || l.Count <= RepairConfiguration.MaxLines)
            .WithMessage($"Use at most {RepairConfiguration.MaxLines} lines.");
        RuleForEach(r => r.Lines).NotNull().SetValidator(new RepairLineValidator());
        RuleFor(r => r.Cost).Null().When(r => r.Lines is { Count: > 0 }).WithMessage("Give the cost or the lines, not both.");
        RuleFor(r => r.Lines).Must(l => l!.Sum(x => x.Amount) <= RepairConfiguration.MaxCost)
            .When(r => r.Lines is { Count: > 0 } && r.Lines.All(x => x is { Quantity: > 0 and <= RepairLineValidator.MaxQuantity, UnitCost: >= 0 and <= RepairConfiguration.MaxCost }))
            .WithMessage($"The lines add up to more than {RepairConfiguration.MaxCost:0}.");
        RuleFor(r => r.Note).MaximumLength(RepairConfiguration.MaxTextLength)
            .WithMessage($"Use at most {RepairConfiguration.MaxTextLength} characters.");
    }
}

internal static class RepairRuleExtensions
{
    public static IRuleBuilderOptions<T, string> ValidRepairText<T>(this IRuleBuilder<T, string> rule) =>
        rule.NotEmpty().WithMessage("Describe what is wrong.")
            .MaximumLength(RepairConfiguration.MaxTextLength).WithMessage($"Use at most {RepairConfiguration.MaxTextLength} characters.");
}

/// <summary>The row a repair is read as, before its times are shown at the branch. Initialised by member so queries can filter and order on it.</summary>
internal sealed class RepairRow
{
    public required Repair Repair { get; init; }

    public required string AssetTag { get; init; }

    public required int ProductId { get; init; }

    public required string ProductName { get; init; }

    public required int BranchId { get; init; }

    public required int RegionId { get; init; }

    public required string TimeZoneId { get; init; }

    public required Currency Currency { get; init; }

    public required string OpenedByName { get; init; }

    public required string? ClosedByName { get; init; }
}

internal static class RepairViews
{
    /// <summary>Repairs with their unit, product, branch, region currency and the names of who opened and closed them.</summary>
    public static IQueryable<RepairRow> Query(AppDbContext db) =>
        from r in db.Repairs().AsNoTracking()
        join a in db.Assets() on r.AssetId equals a.Id
        join p in db.Products() on a.ProductId equals p.Id
        join b in db.Set<Branch>() on a.BranchId equals b.Id
        join g in db.Set<Region>() on b.RegionId equals g.Id
        join o in db.Users on r.OpenedBy equals o.Id
        join c in db.Users on r.ClosedBy equals c.Id into closers
        from closer in closers.DefaultIfEmpty()
        select new RepairRow
        {
            Repair = r,
            AssetTag = a.AssetTag,
            ProductId = p.Id,
            ProductName = p.Name,
            BranchId = b.Id,
            RegionId = b.RegionId,
            TimeZoneId = b.TimeZoneId,
            Currency = g.Currency,
            OpenedByName = o.DisplayName,
            ClosedByName = closer == null ? null : closer.DisplayName,
        };

    public static RepairResponse ToResponse(RepairRow row, DateTimeOffset now)
    {
        var repair = row.Repair;
        var opened = BranchRules.LocalDate(repair.OpenedAt, row.TimeZoneId);
        var until = BranchRules.LocalDate(repair.ClosedAt ?? now, row.TimeZoneId);
        return new RepairResponse(
            repair.Id,
            repair.AssetId,
            row.AssetTag,
            row.ProductId,
            row.ProductName,
            row.BranchId,
            repair.OrderId,
            repair.Description,
            BranchTime.AtBranch(repair.OpenedAt, row.TimeZoneId),
            row.OpenedByName,
            repair.Status,
            repair.Outcome,
            repair.Cost,
            row.Currency,
            repair.ClosedAt is { } closed ? BranchTime.AtBranch(closed, row.TimeZoneId) : null,
            row.ClosedByName,
            repair.ClosingNote,
            RepairLine.Read(repair.Lines),
            repair.Repairer,
            repair.RepairerReference,
            repair.Status is RepairStatus.Open or RepairStatus.Closed ? Math.Max(0, until.DayNumber - opened.DayNumber) : 0,
            repair.ScheduledStartAt is { } starts ? BranchTime.AtBranch(starts, row.TimeZoneId) : null,
            repair.ScheduledDays,
            ETags.ToVersion(repair.RowVersion));
    }
}

public static class RepairEndpoints
{
    public static RouteGroupBuilder MapRepairs(this RouteGroupBuilder api)
    {
        api.MapGet("/branches/{id:int}/repairs", ListForBranchAsync)
            .WithTags("Catalogue")
            .WithName("ListBranchRepairs")
            .ProducesProblem(StatusCodes.Status404NotFound);
        api.MapGet("/assets/{id:int}/repairs", ListForAssetAsync)
            .WithTags("Catalogue")
            .WithName("ListAssetRepairs")
            .ProducesProblem(StatusCodes.Status404NotFound);
        api.MapPost("/assets/{id:int}/repairs", OpenAsync)
            .WithTags("Catalogue")
            .WithName("OpenRepair")
            .WithValidation<OpenRepairRequest>()
            .WritesETag()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        api.MapPost("/assets/{id:int}/repairs/scheduled", ScheduleAsync)
            .WithTags("Catalogue")
            .WithName("ScheduleRepair")
            .WithValidation<ScheduleRepairRequest>()
            .WritesETag()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        var repairs = api.MapGroup("/repairs").WithTags("Catalogue");
        repairs.MapPost("/{id:int}/start", StartAsync)
            .WithName("StartRepair")
            .WritesETag()
            .RequiresIfMatch()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        repairs.MapPost("/{id:int}/cancel", CancelAsync)
            .WithName("CancelRepair")
            .WritesETag()
            .RequiresIfMatch()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        repairs.MapGet("/{id:int}", GetAsync).WithName("GetRepair").WritesETag().ProducesProblem(StatusCodes.Status404NotFound);
        repairs.MapPut("/{id:int}", UpdateAsync)
            .WithName("UpdateRepair")
            .WithValidation<UpdateRepairRequest>()
            .WritesETag()
            .RequiresIfMatch()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        repairs.MapPost("/{id:int}/close", CloseAsync)
            .WithName("CloseRepair")
            .WithValidation<CloseRepairRequest>()
            .WritesETag()
            .RequiresIfMatch()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        return api;
    }

    private static ProblemHttpResult NotFound() => ApiProblem.NotFound("The repair");

    private static Task<bool> CanWorkAsync(IAuthorizationService authorization, ClaimsPrincipal user, int branchId, int regionId) =>
        authorization.IsAllowedAsync(user, new BranchRef(branchId, regionId), Policies.WorkAtBranch);

    /// <summary>
    /// A branch's repairs. Open ones come oldest first, scheduled ones soonest first, closed and cancelled ones newest first. Whoever may work
    /// at the branch can read them; for anyone else the branch is not found.
    /// </summary>
    private static async Task<Results<Ok<PagedResult<RepairResponse>>, ProblemHttpResult, ValidationProblem>> ListForBranchAsync(
        int id,
        [Description("Open (the default), Scheduled, Closed or Cancelled.")] RepairStatus? status,
        [Description("Page number, from 1. Values out of range are clamped.")] int? page,
        [Description("Items per page, 1 to 100, default 20. Values out of range are clamped.")] int? pageSize,
        AppDbContext db,
        IAuthorizationService authorization,
        ClaimsPrincipal user,
        TimeProvider time,
        CancellationToken ct)
    {
        var branch = await db.Set<Branch>().AsNoTracking().SingleOrDefaultAsync(b => b.Id == id, ct);
        if (branch is null || !await CanWorkAsync(authorization, user, branch.Id, branch.RegionId))
        {
            return ApiProblem.NotFound("The branch");
        }

        var wanted = status ?? RepairStatus.Open;
        var query = RepairViews.Query(db).Where(r => r.BranchId == id && r.Repair.Status == wanted);
        var ordered = wanted switch
        {
            RepairStatus.Open => query.OrderBy(r => r.Repair.OpenedAt).ThenBy(r => r.Repair.Id),
            RepairStatus.Scheduled => query.OrderBy(r => r.Repair.ScheduledStartAt).ThenBy(r => r.Repair.Id),
            _ => query.OrderByDescending(r => r.Repair.ClosedAt).ThenByDescending(r => r.Repair.Id),
        };
        var (p, size) = Paging.Normalize(page, pageSize);
        var total = await ordered.CountAsync(ct);
        var rows = await ordered.Skip((p - 1) * size).Take(size).ToListAsync(ct);
        var now = time.GetUtcNow();
        return TypedResults.Ok(new PagedResult<RepairResponse>([.. rows.Select(r => RepairViews.ToResponse(r, now))], p, size, total));
    }

    /// <summary>A unit's repairs, newest first.</summary>
    private static async Task<Results<Ok<List<RepairResponse>>, ProblemHttpResult>> ListForAssetAsync(
        int id, AppDbContext db, IAuthorizationService authorization, ClaimsPrincipal user, TimeProvider time, CancellationToken ct)
    {
        var unit = await db.Assets().AsNoTracking().Where(a => a.Id == id)
            .Join(db.Set<Branch>().AsNoTracking(), a => a.BranchId, b => b.Id, (a, b) => new { BranchId = b.Id, b.RegionId })
            .SingleOrDefaultAsync(ct);
        if (unit is null || !await CanWorkAsync(authorization, user, unit.BranchId, unit.RegionId))
        {
            return ApiProblem.NotFound("The asset");
        }

        var rows = await RepairViews.Query(db).Where(r => r.Repair.AssetId == id)
            .OrderByDescending(r => r.Repair.OpenedAt).ThenByDescending(r => r.Repair.Id)
            .ToListAsync(ct);
        var now = time.GetUtcNow();
        return TypedResults.Ok(rows.Select(r => RepairViews.ToResponse(r, now)).ToList());
    }

    private static async Task<Results<Ok<RepairResponse>, ProblemHttpResult>> GetAsync(
        int id, AppDbContext db, IAuthorizationService authorization, ClaimsPrincipal user, TimeProvider time, HttpResponse response, CancellationToken ct)
    {
        var row = await RepairViews.Query(db).SingleOrDefaultAsync(r => r.Repair.Id == id, ct);
        if (row is null || !await CanWorkAsync(authorization, user, row.BranchId, row.RegionId))
        {
            return NotFound();
        }

        ETags.Write(response, row.Repair.RowVersion);
        return TypedResults.Ok(RepairViews.ToResponse(row, time.GetUtcNow()));
    }

    /// <summary>
    /// Opens a repair of a unit that is in service and not out on rent, and puts the unit under
    /// repair, in one save. Whoever may work at the unit's branch may open one.
    /// </summary>
    private static async Task<Results<Created<RepairResponse>, ProblemHttpResult, ValidationProblem>> OpenAsync(
        int id,
        OpenRepairRequest request,
        AppDbContext db,
        IAuthorizationService authorization,
        ClaimsPrincipal user,
        ICurrentUser currentUser,
        TimeProvider time,
        HttpResponse response,
        CancellationToken ct)
    {
        var asset = await db.Assets().SingleOrDefaultAsync(a => a.Id == id, ct);
        var branch = asset is null ? null : await db.Set<Branch>().AsNoTracking().SingleAsync(b => b.Id == asset.BranchId, ct);
        if (asset is null || branch is null || !await CanWorkAsync(authorization, user, branch.Id, branch.RegionId))
        {
            return ApiProblem.NotFound("The asset");
        }

        if (asset.Status != AssetStatus.InService)
        {
            return ApiProblem.Conflict(
                ErrorCodes.InvalidTransition,
                asset.Status == AssetStatus.Retired ? "A retired asset stays retired." : "The asset is already under repair.");
        }

        if (await db.Repairs().AnyAsync(r => r.AssetId == asset.Id && r.Status == RepairStatus.Scheduled, ct))
        {
            return ApiProblem.Conflict(ErrorCodes.InvalidTransition, "A repair of this unit is already booked.", "Start it, or cancel it.");
        }

        var now = time.GetUtcNow();
        if (await IsOnRentAsync(db, asset.Id, now, ct))
        {
            return ApiProblem.Conflict(ErrorCodes.Conflict, "The unit is out on rent.", "Check it in first.");
        }

        var userId = currentUser.UserId ?? throw new InvalidOperationException("A repair needs a signed-in user.");
        var description = request.Description.Trim();
        var repair = new Repair
        {
            AssetId = asset.Id,
            Description = description,
            OpenedAt = now,
            OpenedBy = userId,
            Status = RepairStatus.Open,
        };
        db.Repairs().Add(repair);
        db.AssetStatusChanges().Add(new AssetStatusChange
        {
            AssetId = asset.Id,
            FromStatus = AssetStatus.InService,
            ToStatus = AssetStatus.UnderRepair,
            Reason = AssetRepairService.Shorten(description, AssetStatusChangeConfiguration.MaxReasonLength),
            At = now,
            By = userId,
        });
        asset.Status = AssetStatus.UnderRepair;
        if (await TrySaveAsync(db, ct) is { } problem)
        {
            return problem;
        }

        var row = await RepairViews.Query(db).SingleAsync(r => r.Repair.Id == repair.Id, ct);
        ETags.Write(response, row.Repair.RowVersion);
        return TypedResults.Created($"/api/repairs/{repair.Id}", RepairViews.ToResponse(row, now));
    }

    /// <summary>Corrects the description of an open repair and names its outside repairer; needs <c>If-Match</c>.</summary>
    private static async Task<Results<Ok<RepairResponse>, ProblemHttpResult, ValidationProblem>> UpdateAsync(
        int id,
        UpdateRepairRequest request,
        AppDbContext db,
        IAuthorizationService authorization,
        ClaimsPrincipal user,
        TimeProvider time,
        HttpContext http,
        CancellationToken ct)
    {
        var repair = await db.Repairs().SingleOrDefaultAsync(r => r.Id == id, ct);
        var scope = repair is null ? null : await ScopeOfAsync(db, repair.AssetId, ct);
        if (repair is null || scope is null || !await CanWorkAsync(authorization, user, scope.BranchId, scope.RegionId))
        {
            return NotFound();
        }

        if (ETags.CheckIfMatch(http.Request, repair.RowVersion) is { } versionProblem)
        {
            return versionProblem;
        }

        if (repair.Status is not (RepairStatus.Open or RepairStatus.Scheduled))
        {
            return ApiProblem.Conflict(ErrorCodes.InvalidTransition, "A closed repair cannot be changed.");
        }

        repair.Description = request.Description.Trim();
        repair.Repairer = string.IsNullOrWhiteSpace(request.Repairer) ? null : request.Repairer.Trim();
        repair.RepairerReference = string.IsNullOrWhiteSpace(request.RepairerReference) ? null : request.RepairerReference.Trim();
        if (await TrySaveAsync(db, ct) is { } problem)
        {
            return problem;
        }

        var row = await RepairViews.Query(db).SingleAsync(r => r.Repair.Id == id, ct);
        ETags.Write(http.Response, row.Repair.RowVersion);
        return TypedResults.Ok(RepairViews.ToResponse(row, time.GetUtcNow()));
    }

    /// <summary>
    /// Closes an open repair. <c>Repaired</c> puts the unit back in service; <c>Retired</c> retires
    /// it, which only an admin or the region manager of its branch may do. Needs <c>If-Match</c>.
    /// </summary>
    private static async Task<Results<Ok<RepairResponse>, ProblemHttpResult, ValidationProblem>> CloseAsync(
        int id,
        CloseRepairRequest request,
        AppDbContext db,
        IAuthorizationService authorization,
        ClaimsPrincipal user,
        ICurrentUser currentUser,
        TimeProvider time,
        HttpContext http,
        CancellationToken ct)
    {
        var repair = await db.Repairs().SingleOrDefaultAsync(r => r.Id == id, ct);
        var scope = repair is null ? null : await ScopeOfAsync(db, repair.AssetId, ct);
        if (repair is null || scope is null || !await CanWorkAsync(authorization, user, scope.BranchId, scope.RegionId))
        {
            return NotFound();
        }

        if (request.Outcome == RepairOutcome.Retired
            && !await authorization.IsAllowedAsync(user, new BranchRef(scope.BranchId, scope.RegionId), Policies.ManageBranch))
        {
            return ApiProblem.Forbidden("Only an admin or the region manager of the asset's branch can retire a unit.");
        }

        if (ETags.CheckIfMatch(http.Request, repair.RowVersion) is { } versionProblem)
        {
            return versionProblem;
        }

        if (repair.Status != RepairStatus.Open)
        {
            return ApiProblem.Conflict(ErrorCodes.InvalidTransition, "Only an open repair can be closed.");
        }

        var asset = await db.Assets().SingleAsync(a => a.Id == repair.AssetId, ct);
        var now = time.GetUtcNow();
        var userId = currentUser.UserId ?? throw new InvalidOperationException("A repair needs a signed-in user.");
        var note = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim();
        repair.Status = RepairStatus.Closed;
        repair.Outcome = request.Outcome;
        var lines = (request.Lines ?? []).Select(l => l with { Description = l.Description.Trim() }).ToList();
        repair.Lines = RepairLine.Write(lines);
        repair.Cost = lines.Count > 0 ? lines.Sum(l => l.Amount) : request.Cost;
        repair.ClosedAt = now;
        repair.ClosedBy = userId;
        repair.ClosingNote = note;
        var to = request.Outcome == RepairOutcome.Repaired ? AssetStatus.InService : AssetStatus.Retired;
        db.AssetStatusChanges().Add(new AssetStatusChange
        {
            AssetId = asset.Id,
            FromStatus = asset.Status,
            ToStatus = to,
            Reason = AssetRepairService.Shorten(note ?? (to == AssetStatus.InService ? "Repaired" : "Not worth repairing"), AssetStatusChangeConfiguration.MaxReasonLength),
            At = now,
            By = userId,
        });
        asset.Status = to;
        if (await TrySaveAsync(db, ct) is { } problem)
        {
            return problem;
        }

        var row = await RepairViews.Query(db).SingleAsync(r => r.Repair.Id == id, ct);
        ETags.Write(http.Response, row.Repair.RowVersion);
        return TypedResults.Ok(RepairViews.ToResponse(row, now));
    }

    /// <summary>
    /// Books a repair to start later (M22): a maintenance block holds its days and the unit stays
    /// in service. A unit has at most one repair that is open or booked.
    /// </summary>
    private static async Task<Results<Created<RepairResponse>, ProblemHttpResult, ValidationProblem>> ScheduleAsync(
        int id,
        ScheduleRepairRequest request,
        AppDbContext db,
        IAvailabilityService availability,
        IAuthorizationService authorization,
        ClaimsPrincipal user,
        ICurrentUser currentUser,
        TimeProvider time,
        HttpResponse response,
        CancellationToken ct)
    {
        var asset = await db.Assets().AsNoTracking().SingleOrDefaultAsync(a => a.Id == id, ct);
        var branch = asset is null ? null : await db.Set<Branch>().AsNoTracking().SingleAsync(b => b.Id == asset.BranchId, ct);
        if (asset is null || branch is null || !await CanWorkAsync(authorization, user, branch.Id, branch.RegionId))
        {
            return ApiProblem.NotFound("The asset");
        }

        if (asset.Status != AssetStatus.InService
            || await db.Repairs().AnyAsync(r => r.AssetId == id && (r.Status == RepairStatus.Open || r.Status == RepairStatus.Scheduled), ct))
        {
            return ApiProblem.Conflict(ErrorCodes.InvalidTransition, "Only a unit in service with no repair open or booked can have one booked.");
        }

        var now = time.GetUtcNow();
        var (period, errors) = await BookingPeriod.CheckAsync(
            branch.Id, branch.TimeZoneId, request.StartAt, request.StartAt.AddDays(request.Days), PeriodFields.Booking, now, calendar: null, ct);
        if (period is null)
        {
            return ApiProblem.Validation(errors);
        }

        var description = request.Description.Trim();
        var blocked = await availability.BlockAsync(
            new BlockRequest(
                [id], period.Value.StartAt, period.Value.EndAt,
                AssetRepairService.Shorten($"Repair: {description}", BookingConfiguration.MaxNoteLength), BookingPurpose.Repair),
            ct);
        if (blocked is not BlockResult.Blocked booking)
        {
            return ApiProblem.Conflict(ErrorCodes.Conflict, "The unit is booked in those days.");
        }

        var repair = new Repair
        {
            AssetId = id,
            Description = description,
            OpenedAt = now,
            OpenedBy = currentUser.UserId ?? throw new InvalidOperationException("A repair needs a signed-in user."),
            Status = RepairStatus.Scheduled,
            ScheduledStartAt = period.Value.StartAt,
            ScheduledDays = request.Days,
            BlockGroupId = booking.GroupId,
            Repairer = string.IsNullOrWhiteSpace(request.Repairer) ? null : request.Repairer.Trim(),
            RepairerReference = string.IsNullOrWhiteSpace(request.RepairerReference) ? null : request.RepairerReference.Trim(),
        };
        db.Repairs().Add(repair);
        if (await TrySaveAsync(db, ct) is { } problem)
        {
            await availability.ReleaseAsync(booking.GroupId, ct);
            return problem;
        }

        var row = await RepairViews.Query(db).SingleAsync(r => r.Repair.Id == repair.Id, ct);
        ETags.Write(response, row.Repair.RowVersion);
        return TypedResults.Created($"/api/repairs/{repair.Id}", RepairViews.ToResponse(row, now));
    }

    /// <summary>Starts a booked repair (M22): it opens, the unit goes under repair and the block is released. Needs <c>If-Match</c>.</summary>
    private static async Task<Results<Ok<RepairResponse>, ProblemHttpResult>> StartAsync(
        int id,
        AppDbContext db,
        IAvailabilityService availability,
        IAuthorizationService authorization,
        ClaimsPrincipal user,
        ICurrentUser currentUser,
        TimeProvider time,
        HttpContext http,
        CancellationToken ct)
    {
        var (repair, problem) = await ScheduledAsync(db, id, authorization, user, http, ct);
        if (repair is null)
        {
            return problem!;
        }

        var asset = await db.Assets().SingleAsync(a => a.Id == repair.AssetId, ct);
        var now = time.GetUtcNow();
        if (asset.Status != AssetStatus.InService)
        {
            return ApiProblem.Conflict(ErrorCodes.InvalidTransition, "The unit is not in service.", "Cancel this repair.");
        }

        if (await IsOnRentAsync(db, asset.Id, now, ct))
        {
            return ApiProblem.Conflict(ErrorCodes.Conflict, "The unit is out on rent.", "Check it in first.");
        }

        var userId = currentUser.UserId ?? throw new InvalidOperationException("A repair needs a signed-in user.");
        repair.Status = RepairStatus.Open;
        repair.OpenedAt = now;
        repair.OpenedBy = userId;
        db.AssetStatusChanges().Add(new AssetStatusChange
        {
            AssetId = asset.Id,
            FromStatus = AssetStatus.InService,
            ToStatus = AssetStatus.UnderRepair,
            Reason = AssetRepairService.Shorten(repair.Description, AssetStatusChangeConfiguration.MaxReasonLength),
            At = now,
            By = userId,
        });
        asset.Status = AssetStatus.UnderRepair;
        if (await TrySaveAsync(db, ct) is { } saveProblem)
        {
            return saveProblem;
        }

        await availability.ReleaseAsync(repair.BlockGroupId!.Value, ct);
        return await AnswerAsync(db, id, now, http, ct);
    }

    /// <summary>Cancels a booked repair and frees its days (M22). Needs <c>If-Match</c>.</summary>
    private static async Task<Results<Ok<RepairResponse>, ProblemHttpResult>> CancelAsync(
        int id,
        AppDbContext db,
        IAvailabilityService availability,
        IAuthorizationService authorization,
        ClaimsPrincipal user,
        ICurrentUser currentUser,
        TimeProvider time,
        HttpContext http,
        CancellationToken ct)
    {
        var (repair, problem) = await ScheduledAsync(db, id, authorization, user, http, ct);
        if (repair is null)
        {
            return problem!;
        }

        var now = time.GetUtcNow();
        repair.Status = RepairStatus.Cancelled;
        repair.ClosedAt = now;
        repair.ClosedBy = currentUser.UserId ?? throw new InvalidOperationException("A repair needs a signed-in user.");
        if (await TrySaveAsync(db, ct) is { } saveProblem)
        {
            return saveProblem;
        }

        await availability.ReleaseAsync(repair.BlockGroupId!.Value, ct);
        return await AnswerAsync(db, id, now, http, ct);
    }

    /// <summary>A booked repair in the user's scope whose version the request sent.</summary>
    private static async Task<(Repair? Repair, ProblemHttpResult? Problem)> ScheduledAsync(
        AppDbContext db, int id, IAuthorizationService authorization, ClaimsPrincipal user, HttpContext http, CancellationToken ct)
    {
        var repair = await db.Repairs().SingleOrDefaultAsync(r => r.Id == id, ct);
        var scope = repair is null ? null : await ScopeOfAsync(db, repair.AssetId, ct);
        if (repair is null || scope is null || !await CanWorkAsync(authorization, user, scope.BranchId, scope.RegionId))
        {
            return (null, NotFound());
        }

        if (ETags.CheckIfMatch(http.Request, repair.RowVersion) is { } versionProblem)
        {
            return (null, versionProblem);
        }

        return repair.Status == RepairStatus.Scheduled
            ? (repair, null)
            : (null, ApiProblem.Conflict(ErrorCodes.InvalidTransition, "Only a booked repair can be started or cancelled."));
    }

    private static async Task<Ok<RepairResponse>> AnswerAsync(AppDbContext db, int id, DateTimeOffset now, HttpContext http, CancellationToken ct)
    {
        var row = await RepairViews.Query(db).SingleAsync(r => r.Repair.Id == id, ct);
        ETags.Write(http.Response, row.Repair.RowVersion);
        return TypedResults.Ok(RepairViews.ToResponse(row, now));
    }

    private sealed record Scope(int BranchId, int RegionId);

    private static Task<Scope?> ScopeOfAsync(AppDbContext db, int assetId, CancellationToken ct) =>
        db.Assets().AsNoTracking().Where(a => a.Id == assetId)
            .Join(db.Set<Branch>().AsNoTracking(), a => a.BranchId, b => b.Id, (a, b) => new Scope(b.Id, b.RegionId))
            .SingleOrDefaultAsync(ct);

    /// <summary>A unit is on rent while a live order booking of it has started and not yet ended.</summary>
    private static Task<bool> IsOnRentAsync(AppDbContext db, int assetId, DateTimeOffset now, CancellationToken ct) =>
        db.Bookings().AsNoTracking().AnyAsync(
            b => b.AssetId == assetId && b.Kind == BookingKind.Order && b.Status == BookingStatus.Active && b.StartAt <= now && b.BlockedUntil > now, ct);

    /// <summary>
    /// Saves, turning a second repair opened at the same moment, or a unit changed by someone else
    /// in between, into 409 <c>CONFLICT</c>.
    /// </summary>
    private static async Task<ProblemHttpResult?> TrySaveAsync(AppDbContext db, CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
            return null;
        }
        catch (Exception exception) when (exception is DbUpdateConcurrencyException || (exception is DbUpdateException update && DbErrors.IsUniqueViolation(update)))
        {
            return ApiProblem.Conflict(ErrorCodes.Conflict, "The unit was changed by someone else. Reload and try again.");
        }
    }
}
