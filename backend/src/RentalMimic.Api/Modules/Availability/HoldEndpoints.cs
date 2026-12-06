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

/// <summary>A hold on units of one product at one branch. The times are the branch's local time, without an offset.</summary>
public sealed record CreateHoldRequest(int BranchId, int ProductId, int Quantity, DateTime StartAt, DateTime EndAt);

public sealed record HeldAsset(int AssetId, string AssetTag);

/// <summary>The held units, with the times as instants at the branch's offset.</summary>
public sealed record HoldResponse(
    Guid GroupId,
    int BranchId,
    int ProductId,
    DateTimeOffset StartAt,
    DateTimeOffset EndAt,
    DateTimeOffset BlockedUntil,
    DateTimeOffset ExpiresAt,
    IReadOnlyList<HeldAsset> Assets);

public static class HoldRules
{
    /// <summary>Rule 8: how long a hold lasts.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(15);

    public const int MaxQuantity = 20;

    /// <summary>The longest period a hold, or an order, can cover.</summary>
    public const int MaxDays = 365;

    /// <summary>How far ahead a hold can start.</summary>
    public const int MaxDaysAhead = 365;

    public const string LocalTimeMessage =
        "Use the branch's local time in whole minutes, without an offset, such as 2027-03-01T08:00.";
}

public sealed class CreateHoldRequestValidator : AbstractValidator<CreateHoldRequest>
{
    public CreateHoldRequestValidator()
    {
        RuleFor(h => h.BranchId).GreaterThan(0).WithMessage("Choose a branch.");
        RuleFor(h => h.ProductId).GreaterThan(0).WithMessage("Choose a product.");
        RuleFor(h => h.Quantity).InclusiveBetween(1, HoldRules.MaxQuantity)
            .WithMessage($"Hold 1 to {HoldRules.MaxQuantity} units.");
        RuleFor(h => h.StartAt).Must(BranchTime.IsLocalMinute).WithMessage(HoldRules.LocalTimeMessage);
        RuleFor(h => h.EndAt).Must(BranchTime.IsLocalMinute).WithMessage(HoldRules.LocalTimeMessage)
            .GreaterThan(h => h.StartAt).WithMessage("End after the start.")
            .Must((h, end) => end - h.StartAt <= TimeSpan.FromDays(HoldRules.MaxDays))
            .WithMessage($"Cover at most {HoldRules.MaxDays} days.");
    }
}

public static class HoldEndpoints
{
    public static RouteGroupBuilder MapHolds(this RouteGroupBuilder api)
    {
        var holds = api.MapGroup("/availability/holds").WithTags("Availability");
        holds.MapPost("", CreateAsync)
            .WithName("CreateHold")
            .WithValidation<CreateHoldRequest>()
            .WithIdempotency<CreateHoldRequest>()
            .ProducesProblem(StatusCodes.Status403Forbidden);
        holds.MapDelete("/{groupId:guid}", ReleaseAsync)
            .WithName("ReleaseHold")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);
        return api;
    }

    /// <summary>
    /// Holds free units for 15 minutes, picked in asset-tag order. The period must start and end
    /// while the branch is open. 409 <c>NOT_AVAILABLE</c> says how many are free, in <c>free</c>.
    /// Staff can hold at their home branch, region managers in their region, admins anywhere.
    /// </summary>
    private static async Task<Results<Created<HoldResponse>, ProblemHttpResult, ValidationProblem>> CreateAsync(
        CreateHoldRequest request,
        AppDbContext db,
        IAvailabilityService availability,
        IBranchCalendar calendar,
        IAuthorizationService authorization,
        ClaimsPrincipal user,
        TimeProvider time,
        CancellationToken ct)
    {
        var branch = await db.Set<Branch>().AsNoTracking()
            .Where(b => b.Id == request.BranchId)
            .Select(b => new { b.Id, b.RegionId, b.TimeZoneId, b.IsActive })
            .SingleOrDefaultAsync(ct);
        if (branch is null)
        {
            return ApiProblem.Validation("branchId", "Choose a branch.");
        }

        if (!await authorization.IsAllowedAsync(user, new BranchRef(branch.Id, branch.RegionId), Policies.WorkAtBranch))
        {
            return ApiProblem.Forbidden("You can hold units only at a branch where you work.");
        }

        if (!branch.IsActive)
        {
            return ApiProblem.Validation("branchId", "This branch is no longer active.");
        }

        var product = await db.Products().AsNoTracking()
            .Where(p => p.Id == request.ProductId)
            .Select(p => new { p.IsActive })
            .SingleOrDefaultAsync(ct);
        if (product is null)
        {
            return ApiProblem.Validation("productId", "Choose a product.");
        }

        if (!product.IsActive)
        {
            return ApiProblem.Validation("productId", "This product is no longer offered.");
        }

        var (period, errors) = await CheckPeriodAsync(
            calendar, branch.Id, branch.TimeZoneId, request.StartAt, request.EndAt, time.GetUtcNow(), ct);
        if (period is null)
        {
            return ApiProblem.Validation(errors);
        }

        var result = await availability.HoldAsync(
            new AllocationRequest(branch.Id, request.ProductId, request.Quantity, period.Value.StartAt, period.Value.EndAt), ct);
        return result switch
        {
            AllocationResult.Allocated held => TypedResults.Created(
                (string?)null,
                new HoldResponse(
                    held.GroupId,
                    branch.Id,
                    request.ProductId,
                    BranchTime.AtBranch(period.Value.StartAt, branch.TimeZoneId),
                    BranchTime.AtBranch(period.Value.EndAt, branch.TimeZoneId),
                    BranchTime.AtBranch(held.BlockedUntil, branch.TimeZoneId),
                    BranchTime.AtBranch(held.ExpiresAt!.Value, branch.TimeZoneId),
                    [.. held.Assets.Select(a => new HeldAsset(a.AssetId, a.AssetTag))])),
            AllocationResult.NotAvailable notAvailable => NotAvailable(request.Quantity, notAvailable.Free),
            _ => throw new InvalidOperationException("Unknown allocation result."),
        };
    }

    /// <summary>Releases a hold before it expires. Releasing one that has expired or was released already changes nothing.</summary>
    private static async Task<Results<NoContent, ProblemHttpResult>> ReleaseAsync(
        Guid groupId,
        AppDbContext db,
        IAvailabilityService availability,
        IAuthorizationService authorization,
        ClaimsPrincipal user,
        CancellationToken ct)
    {
        var branch = await (
            from b in db.Bookings()
            join a in db.Assets() on b.AssetId equals a.Id
            join br in db.Set<Branch>() on a.BranchId equals br.Id
            where b.GroupId == groupId && b.Kind == BookingKind.Hold
            select new BranchRef(br.Id, br.RegionId)).FirstOrDefaultAsync(ct);
        if (branch is null)
        {
            return ApiProblem.NotFound("The hold");
        }

        if (!await authorization.IsAllowedAsync(user, branch, Policies.WorkAtBranch))
        {
            return ApiProblem.Forbidden("You can release holds only at a branch where you work.");
        }

        await availability.ReleaseAsync(groupId, ct);
        return TypedResults.NoContent();
    }

    /// <summary>
    /// Rules 5 and 6 for a branch-local period: both ends exist at the branch, the start is not in
    /// the past or too far ahead, and the branch is open at both ends. Returns the instants, or the
    /// field errors.
    /// </summary>
    internal static async Task<((DateTimeOffset StartAt, DateTimeOffset EndAt)? Period, Dictionary<string, string[]> Errors)> CheckPeriodAsync(
        IBranchCalendar calendar,
        int branchId,
        string timeZoneId,
        DateTime localStart,
        DateTime localEnd,
        DateTimeOffset now,
        CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        var startAt = BranchTime.ToInstant(localStart, timeZoneId);
        var endAt = BranchTime.ToInstant(localEnd, timeZoneId);
        const string Skipped = "This time does not exist at the branch: the clocks go forward then.";
        if (startAt is null)
        {
            errors["startAt"] = [Skipped];
        }
        else if (startAt < now)
        {
            errors["startAt"] = ["Choose a start that is not in the past."];
        }
        else if (startAt > now.AddDays(HoldRules.MaxDaysAhead))
        {
            errors["startAt"] = [$"Choose a start within {HoldRules.MaxDaysAhead} days."];
        }

        if (endAt is null)
        {
            errors["endAt"] = [Skipped];
        }

        if (errors.Count > 0)
        {
            return (null, errors);
        }

        var days = await calendar.GetAsync(branchId, DateOnly.FromDateTime(localStart), DateOnly.FromDateTime(localEnd), ct)
            ?? throw new InvalidOperationException($"Branch {branchId} has no calendar.");
        foreach (var (field, message) in OpeningHoursRule.Check(days, localStart, localEnd, "startAt", "endAt"))
        {
            errors[field] = [message];
        }

        return errors.Count > 0 ? (null, errors) : ((startAt!.Value, endAt!.Value), errors);
    }

    private static ProblemHttpResult NotAvailable(int wanted, int free) =>
        TypedResults.Problem(
            title: "Not enough units are free for this period.",
            detail: free == 0 ? "None is free." : $"{free} of the {wanted} asked for {(free == 1 ? "is" : "are")} free.",
            statusCode: StatusCodes.Status409Conflict,
            extensions: new Dictionary<string, object?> { [ApiProblem.CodeKey] = ErrorCodes.NotAvailable, ["free"] = free });
}
