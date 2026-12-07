using System.ComponentModel;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Infrastructure.Errors;
using RentalMimic.Api.Infrastructure.Http;
using RentalMimic.Api.Infrastructure.Idempotency;
using RentalMimic.Api.Infrastructure.OpenApi;
using RentalMimic.Api.Infrastructure.Security;
using RentalMimic.Api.Infrastructure.Validation;
using RentalMimic.Api.Modules.Availability;
using RentalMimic.Api.Modules.Branches;
using RentalMimic.Api.Modules.Catalogue;

namespace RentalMimic.Api.Modules.Transfers;

/// <summary>Listing, planning and reading transfers, and the units a transfer could take.</summary>
public static class TransferEndpoints
{
    public static RouteGroupBuilder MapTransfers(this RouteGroupBuilder api)
    {
        var transfers = api.MapGroup("/transfers").WithTags("Transfers");

        transfers.MapGet("", ListAsync).WithName("ListTransfers");
        transfers.MapPost("", CreateAsync)
            .WithName("CreateTransfer")
            .WithValidation<CreateTransferRequest>()
            .WithIdempotency<CreateTransferRequest>()
            .WritesETag()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict);
        transfers.MapGet("/candidates", CandidatesAsync)
            .WithName("ListTransferCandidates")
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden);
        transfers.MapGet("/{id:int}", GetAsync).WithName("GetTransfer").WritesETag().ProducesProblem(StatusCodes.Status404NotFound);

        return api;
    }

    /// <summary>
    /// Transfers by planned dispatch, latest first, that have either end in the user's scope. With
    /// <c>branchId</c>, <c>direction</c> chooses those leaving it or those coming to it.
    /// </summary>
    private static async Task<Ok<PagedResult<TransferSummary>>> ListAsync(
        [Description("Only transfers leaving or coming to this branch.")] int? branchId,
        [Description("With branchId: Out for those leaving it, In for those coming to it; both when left out.")] TransferDirection? direction,
        [Description("Only transfers in this status.")] TransferStatus? status,
        [Description("Page number, from 1. Values out of range are clamped.")] int? page,
        [Description("Items per page, 1 to 100, default 20. Values out of range are clamped.")] int? pageSize,
        AppDbContext db,
        ClaimsPrincipal user,
        CancellationToken ct)
    {
        var transfers = TransferViews.InScope(db, user);
        if (branchId is { } branch)
        {
            transfers = direction switch
            {
                TransferDirection.Out => transfers.Where(t => t.FromBranchId == branch),
                TransferDirection.In => transfers.Where(t => t.ToBranchId == branch),
                _ => transfers.Where(t => t.FromBranchId == branch || t.ToBranchId == branch),
            };
        }

        if (status is { } wanted)
        {
            transfers = transfers.Where(t => t.Status == wanted);
        }

        var branches = db.Set<Branch>().AsNoTracking();
        var paged = await (
            from t in transfers
            join f in branches on t.FromBranchId equals f.Id
            join d in branches on t.ToBranchId equals d.Id
            orderby t.DispatchAt descending, t.Id descending
            select new
            {
                t.Id,
                t.Number,
                t.Status,
                From = new TransferBranch(f.Id, f.Code, f.Name, f.TimeZoneId),
                To = new TransferBranch(d.Id, d.Code, d.Name, d.TimeZoneId),
                t.DispatchAt,
                t.ArriveAt,
                Units = t.Assets.Count,
            }).ToPagedResultAsync(page, pageSize, ct);
        return TypedResults.Ok(new PagedResult<TransferSummary>(
            [.. paged.Items.Select(t => new TransferSummary(
                t.Id,
                t.Number,
                t.Status,
                t.From,
                t.To,
                BranchTime.AtBranch(t.DispatchAt, t.From.TimeZoneId),
                BranchTime.AtBranch(t.ArriveAt, t.To.TimeZoneId),
                t.Units))],
            paged.Page,
            paged.PageSize,
            paged.Total));
    }

    /// <summary>
    /// Plans a transfer, which books each unit from the dispatch on, without end until it is
    /// received. The dispatch falls in the source's opening hours as a start and the arrival in the
    /// destination's as an end. A unit with a live booking that blocks it after the dispatch is
    /// refused with 409 <c>CONFLICT</c>. Region managers plan transfers within their region, and
    /// admins between any two branches.
    /// </summary>
    private static async Task<Results<Created<TransferResponse>, ProblemHttpResult, ValidationProblem>> CreateAsync(
        CreateTransferRequest request,
        AppDbContext db,
        IAvailabilityService availability,
        IBranchCalendar calendar,
        IAuthorizationService authorization,
        ClaimsPrincipal user,
        TimeProvider time,
        HttpResponse response,
        CancellationToken ct)
    {
        var from = await TransferViews.BranchAsync(db, request.FromBranchId, ct);
        var to = await TransferViews.BranchAsync(db, request.ToBranchId, ct);
        var errors = new Dictionary<string, string[]>();
        if (from is null)
        {
            errors["fromBranchId"] = ["Choose the branch the units leave."];
        }

        if (to is null)
        {
            errors["toBranchId"] = ["Choose the branch the units go to."];
        }

        if (from is null || to is null)
        {
            return ApiProblem.Validation(errors);
        }

        var permissions = TransferPermissions.For(UserScope.From(user), from, to);
        if (!permissions.CanPlan)
        {
            return ApiProblem.Forbidden(TransferPermissions.Forbidden(TransferAction.Cancel));
        }

        if (!from.IsActive)
        {
            errors["fromBranchId"] = ["This branch is no longer active."];
        }

        if (!to.IsActive)
        {
            errors["toBranchId"] = ["This branch is no longer active."];
        }

        var now = time.GetUtcNow();
        var period = await PeriodAsync(request, from, to, now, calendar, errors, ct);
        var assetIds = request.AssetIds.ToList();
        var assets = await db.Assets().AsNoTracking()
            .Where(a => assetIds.Contains(a.Id))
            .Select(a => new { a.Id, a.AssetTag, a.BranchId, a.Status })
            .ToDictionaryAsync(a => a.Id, ct);
        for (var i = 0; i < request.AssetIds.Count; i++)
        {
            var field = $"assetIds[{i}]";
            if (!assets.TryGetValue(request.AssetIds[i], out var asset))
            {
                errors[field] = ["Choose a unit."];
            }
            else if (asset.BranchId != from.Id)
            {
                errors[field] = [$"{asset.AssetTag} is not at {from.Code}."];
            }
            else if (asset.Status == AssetStatus.Retired)
            {
                errors[field] = [$"{asset.AssetTag} is retired."];
            }
        }

        if (period is null || errors.Count > 0)
        {
            return ApiProblem.Validation(errors);
        }

        var (dispatchAt, arriveAt) = period.Value;
        var result = await db.Database.CreateExecutionStrategy().ExecuteAsync<Results<Created<TransferResponse>, ProblemHttpResult, ValidationProblem>>(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(ct);

            // The transfer is saved first for its number, which its bookings carry as their note.
            var transfer = new Transfer
            {
                FromBranchId = from.Id,
                ToBranchId = to.Id,
                Status = TransferStatus.Requested,
                DispatchAt = dispatchAt,
                ArriveAt = arriveAt,
                DispatchDate = DateOnly.FromDateTime(request.DispatchAt),
                ArriveDate = DateOnly.FromDateTime(request.ArriveAt),
                Note = TransferRules.NoteOf(request.Note),
            };
            db.Add(transfer);
            await db.SaveChangesAsync(ct);
            var booked = await availability.BookTransferAsync(
                new TransferBookingRequest(assetIds, dispatchAt, arriveAt, $"{transfer.Number} to {to.Code}"), ct);
            if (booked is not BlockResult.Blocked blocked)
            {
                var tags = ((BlockResult.Busy)booked).AssetTags;
                return ApiProblem.Conflict(
                    ErrorCodes.Conflict,
                    "Units are booked after the dispatch.",
                    $"{Join(tags)} {(tags.Count == 1 ? "is" : "are")} booked after the dispatch.");
            }

            transfer.Assets.AddRange(blocked.Assets.Select(a => new TransferAsset { AssetId = a.AssetId, BookingId = a.BookingId }));
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);

            ETags.Write(response, transfer.RowVersion);
            return TypedResults.Created(
                $"/api/transfers/{transfer.Id}",
                await TransferViews.ToResponseAsync(db, transfer, from, to, permissions, now, ct));
        });
        return result;
    }

    private static async Task<Results<Ok<TransferResponse>, ProblemHttpResult>> GetAsync(
        int id,
        AppDbContext db,
        IAuthorizationService authorization,
        ClaimsPrincipal user,
        TimeProvider time,
        HttpResponse response,
        CancellationToken ct)
    {
        if (await TransferViews.LoadAsync(db, id, authorization, user, ct, tracked: false) is not var (transfer, from, to))
        {
            return NotFound();
        }

        ETags.Write(response, transfer.RowVersion);
        return TypedResults.Ok(await TransferViews.ToResponseAsync(
            db, transfer, from, to, TransferPermissions.For(UserScope.From(user), from, to), time.GetUtcNow(), ct));
    }

    /// <summary>
    /// A product's units at a branch that are not retired, in tag order, each with whether a
    /// transfer dispatched at <c>dispatchAt</c> could take it, or the live booking that stops it.
    /// For those who plan transfers from the branch.
    /// </summary>
    private static async Task<Results<Ok<List<TransferCandidate>>, ValidationProblem, ProblemHttpResult>> CandidatesAsync(
        [Description("The branch the units would leave.")] int branchId,
        [Description("The product.")] int productId,
        [Description("The dispatch on the branch's clock, in whole minutes without an offset, such as 2027-03-01T08:00.")] DateTime dispatchAt,
        AppDbContext db,
        ClaimsPrincipal user,
        TimeProvider time,
        CancellationToken ct)
    {
        var branch = await TransferViews.BranchAsync(db, branchId, ct);
        if (branch is null)
        {
            return ApiProblem.Validation("branchId", "Choose a branch.");
        }

        if (UserScope.From(user) is not { } scope || !BranchScopeRules.CanManageBranch(scope, branch.Ref))
        {
            return ApiProblem.Forbidden("You can plan transfers only from a branch you manage.");
        }

        if (!await db.Products().AnyAsync(p => p.Id == productId, ct))
        {
            return ApiProblem.Validation("productId", "Choose a product.");
        }

        if (!BranchTime.IsLocalMinute(dispatchAt))
        {
            return ApiProblem.Validation("dispatchAt", HoldRules.LocalTimeMessage);
        }

        if (BranchTime.ToInstant(dispatchAt, branch.TimeZoneId) is not { } dispatch)
        {
            return ApiProblem.Validation("dispatchAt", HoldRules.SkippedTimeMessage);
        }

        var units = await db.Assets().AsNoTracking()
            .Where(a => a.BranchId == branch.Id && a.ProductId == productId && a.Status != AssetStatus.Retired)
            .OrderBy(a => a.AssetTag)
            .Select(a => new { a.Id, a.AssetTag, a.Status })
            .ToListAsync(ct);
        var ids = units.Select(u => u.Id).ToList();
        var blockers = (await db.Bookings().AsNoTracking()
                .Live(time.GetUtcNow())
                .Where(b => ids.Contains(b.AssetId) && b.BlockedUntil > dispatch)
                .Select(b => new { b.AssetId, b.Kind, b.StartAt, b.BlockedUntil })
                .ToListAsync(ct))
            .GroupBy(b => b.AssetId)
            .ToDictionary(g => g.Key, g => g.OrderBy(b => b.StartAt).First());
        return TypedResults.Ok(units.Select(u => blockers.TryGetValue(u.Id, out var b)
            ? new TransferCandidate(u.Id, u.AssetTag, u.Status, false, new TransferBlocker(
                b.Kind,
                BranchTime.AtBranch(b.StartAt, branch.TimeZoneId),
                b.BlockedUntil == TransferBookings.OpenEnd ? null : BranchTime.AtBranch(b.BlockedUntil, branch.TimeZoneId)))
            : new TransferCandidate(u.Id, u.AssetTag, u.Status, true, null)).ToList());
    }

    internal static ProblemHttpResult NotFound() => ApiProblem.NotFound("The transfer");

    internal static string Join(IReadOnlyList<string> tags) =>
        tags.Count == 1 ? tags[0] : $"{string.Join(", ", tags.Take(tags.Count - 1))} and {tags[^1]}";

    /// <summary>
    /// The dispatch on the source's clock and the arrival on the destination's, as instants: both
    /// must exist, the dispatch is not in the past and at most 365 days ahead, the arrival is after
    /// it and at most 30 days later, and each falls in its branch's opening hours.
    /// </summary>
    private static async Task<(DateTimeOffset DispatchAt, DateTimeOffset ArriveAt)?> PeriodAsync(
        CreateTransferRequest request,
        TransferBranchInfo from,
        TransferBranchInfo to,
        DateTimeOffset now,
        IBranchCalendar calendar,
        Dictionary<string, string[]> errors,
        CancellationToken ct)
    {
        var dispatchAt = BranchTime.ToInstant(request.DispatchAt, from.TimeZoneId);
        var arriveAt = BranchTime.ToInstant(request.ArriveAt, to.TimeZoneId);
        var thisMinute = now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMinute));
        if (dispatchAt is null)
        {
            errors["dispatchAt"] = [HoldRules.SkippedTimeMessage];
        }
        else if (dispatchAt < thisMinute)
        {
            errors["dispatchAt"] = ["Choose a dispatch that is not in the past."];
        }
        else if (dispatchAt > now.AddDays(HoldRules.MaxDaysAhead))
        {
            errors["dispatchAt"] = [$"Choose a dispatch within {HoldRules.MaxDaysAhead} days."];
        }
        else if (await OpeningHoursAsync(calendar, from.Id, request.DispatchAt, isStart: true, ct) is { } closed)
        {
            errors["dispatchAt"] = [closed];
        }

        if (arriveAt is null)
        {
            errors["arriveAt"] = [HoldRules.SkippedTimeMessage];
        }
        else if (dispatchAt is not null && arriveAt <= dispatchAt)
        {
            errors["arriveAt"] = ["Arrive after the dispatch."];
        }
        else if (dispatchAt is not null && arriveAt > dispatchAt.Value.AddDays(TransferRules.MaxDaysInTransit))
        {
            errors["arriveAt"] = [$"Arrive within {TransferRules.MaxDaysInTransit} days of the dispatch."];
        }
        else if (await OpeningHoursAsync(calendar, to.Id, request.ArriveAt, isStart: false, ct) is { } closed)
        {
            errors["arriveAt"] = [closed];
        }

        return dispatchAt is { } d && arriveAt is { } a && !errors.ContainsKey("dispatchAt") && !errors.ContainsKey("arriveAt") ? (d, a) : null;
    }

    private static async Task<string?> OpeningHoursAsync(IBranchCalendar calendar, int branchId, DateTime local, bool isStart, CancellationToken ct)
    {
        var date = DateOnly.FromDateTime(local);
        var days = await calendar.GetAsync(branchId, date, date, ct) ?? throw new InvalidOperationException($"Branch {branchId} has no calendar.");
        return OpeningHoursRule.ProblemAt(days, local, isStart);
    }
}
