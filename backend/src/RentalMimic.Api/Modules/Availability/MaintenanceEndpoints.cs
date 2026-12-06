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

/// <summary>Chosen assets of one branch, blocked over a branch-local period without an offset.</summary>
public sealed record CreateMaintenanceRequest(IReadOnlyList<int> AssetIds, DateTime StartAt, DateTime EndAt, string Note);

public sealed record MaintenanceResponse(
    Guid GroupId,
    int BranchId,
    DateTimeOffset StartAt,
    DateTimeOffset EndAt,
    string Note,
    IReadOnlyList<BookedAsset> Assets);

public sealed class CreateMaintenanceRequestValidator : AbstractValidator<CreateMaintenanceRequest>
{
    public const int MaxAssets = 20;

    public CreateMaintenanceRequestValidator()
    {
        RuleFor(m => m.AssetIds)
            .Must(ids => ids is { Count: > 0 and <= MaxAssets } && ids.All(id => id > 0) && ids.Distinct().Count() == ids.Count)
            .WithMessage($"Choose 1 to {MaxAssets} different assets.");
        RuleFor(m => m.StartAt).Must(BranchTime.IsLocalMinute).WithMessage(HoldRules.LocalTimeMessage);
        RuleFor(m => m.EndAt).Must(BranchTime.IsLocalMinute).WithMessage(HoldRules.LocalTimeMessage)
            .GreaterThan(m => m.StartAt).WithMessage("End after the start.")
            .Must((m, end) => end - m.StartAt <= TimeSpan.FromDays(HoldRules.MaxDays))
            .WithMessage($"Cover at most {HoldRules.MaxDays} days.");
        RuleFor(m => m.Note).NotEmpty().WithMessage("Say what the maintenance is.")
            .MaximumLength(BookingConfiguration.MaxNoteLength)
            .WithMessage($"Use at most {BookingConfiguration.MaxNoteLength} characters.");
    }
}

public static class MaintenanceEndpoints
{
    public static RouteGroupBuilder MapMaintenance(this RouteGroupBuilder api)
    {
        var maintenance = api.MapGroup("/availability/maintenance").WithTags("Availability");
        maintenance.MapPost("", CreateAsync)
            .WithName("CreateMaintenanceBlock")
            .WithValidation<CreateMaintenanceRequest>()
            .WithIdempotency<CreateMaintenanceRequest>()
            .ProducesProblem(StatusCodes.Status403Forbidden);
        maintenance.MapDelete("/{groupId:guid}", ReleaseAsync)
            .WithName("ReleaseMaintenanceBlock")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);
        return api;
    }

    /// <summary>
    /// Blocks assets of one branch for any period, opening hours or not. Admins and the region
    /// manager of the branch may. A block that conflicts with a live booking, turnaround included,
    /// answers 409 <c>CONFLICT</c> and names the assets.
    /// </summary>
    private static async Task<Results<Created<MaintenanceResponse>, ProblemHttpResult, ValidationProblem>> CreateAsync(
        CreateMaintenanceRequest request,
        AppDbContext db,
        IAvailabilityService availability,
        IAuthorizationService authorization,
        ClaimsPrincipal user,
        TimeProvider time,
        CancellationToken ct)
    {
        var ids = request.AssetIds.ToList();
        var assets = await (
            from a in db.Assets()
            join b in db.Set<Branch>() on a.BranchId equals b.Id
            where ids.Contains(a.Id)
            select new { a.Id, a.AssetTag, a.Status, BranchId = b.Id, b.RegionId, b.TimeZoneId }).ToListAsync(ct);
        if (assets.Count != ids.Count)
        {
            return ApiProblem.Validation("assetIds", "Choose assets that exist.");
        }

        if (assets.Select(a => a.BranchId).Distinct().Count() > 1)
        {
            return ApiProblem.Validation("assetIds", "Choose assets of one branch.");
        }

        var branch = assets[0];
        if (!await authorization.IsAllowedAsync(user, new BranchRef(branch.BranchId, branch.RegionId), Policies.ManageBranch))
        {
            return ApiProblem.Forbidden("Only an admin or the region manager of the assets' branch can block them for maintenance.");
        }

        var retired = assets.Where(a => a.Status == AssetStatus.Retired).Select(a => a.AssetTag).Order(StringComparer.Ordinal).ToList();
        if (retired.Count > 0)
        {
            return ApiProblem.Validation("assetIds", $"Retired assets cannot be blocked: {string.Join(", ", retired)}.");
        }

        var (period, errors) = await BookingPeriod.CheckAsync(
            branch.BranchId, branch.TimeZoneId, request.StartAt, request.EndAt, PeriodFields.Booking, time.GetUtcNow(), calendar: null, ct);
        if (period is null)
        {
            return ApiProblem.Validation(errors);
        }

        var note = request.Note.Trim();
        var result = await availability.BlockAsync(new BlockRequest(ids, period.Value.StartAt, period.Value.EndAt, note), ct);
        return result switch
        {
            BlockResult.Blocked blocked => TypedResults.Created(
                (string?)null,
                new MaintenanceResponse(
                    blocked.GroupId,
                    branch.BranchId,
                    BranchTime.AtBranch(period.Value.StartAt, branch.TimeZoneId),
                    BranchTime.AtBranch(period.Value.EndAt, branch.TimeZoneId),
                    note,
                    [.. blocked.Assets.Select(a => new BookedAsset(a.AssetId, a.AssetTag))])),
            BlockResult.Busy busy => ApiProblem.Conflict(
                ErrorCodes.Conflict,
                "Some of the assets are booked in this period.",
                $"Booked: {string.Join(", ", busy.AssetTags)}."),
            _ => throw new InvalidOperationException("Unknown block result."),
        };
    }

    /// <summary>Ends a maintenance block, for those who may create one.</summary>
    private static Task<Results<NoContent, ProblemHttpResult>> ReleaseAsync(
        Guid groupId,
        AppDbContext db,
        IAvailabilityService availability,
        IAuthorizationService authorization,
        ClaimsPrincipal user,
        CancellationToken ct) =>
        HoldEndpoints.ReleaseGroupAsync(
            groupId,
            BookingKind.Maintenance,
            Policies.ManageBranch,
            "Only an admin or the region manager of the assets' branch can release a maintenance block.",
            db,
            availability,
            authorization,
            user,
            ct);
}
