using System.Globalization;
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
using RentalMimic.Api.Modules.Orders;

namespace RentalMimic.Api.Modules.Transfers;

/// <summary>
/// The actions that move a transfer on. Each needs <c>If-Match</c>, accepts
/// <c>Idempotency-Key</c>, answers 403 to a user who may see the transfer but not take the action,
/// and 409 <c>INVALID_TRANSITION</c> when its status or dates do not allow it.
/// </summary>
public static class TransferActionEndpoints
{
    public static RouteGroupBuilder MapTransferActions(this RouteGroupBuilder api)
    {
        var transfers = api.MapGroup("/transfers").WithTags("Transfers");

        transfers.MapPost("/{id:int}/dispatch", DispatchAsync)
            .WithName("DispatchTransfer")
            .WithIdempotency<NoRequestBody>()
            .Action();
        transfers.MapPost("/{id:int}/receive", ReceiveAsync)
            .WithName("ReceiveTransfer")
            .WithIdempotency<NoRequestBody>()
            .Action();
        transfers.MapPost("/{id:int}/cancel", CancelAsync)
            .WithName("CancelTransfer")
            .WithValidation<CancelTransferRequest>()
            .WithIdempotency<CancelTransferRequest>()
            .Action();

        return api;
    }

    private static RouteHandlerBuilder Action(this RouteHandlerBuilder builder) =>
        builder.WritesETag()
            .RequiresIfMatch()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

    /// <summary>
    /// Sends the units, from the dispatch date at the source. Every unit must still be at the
    /// source, not retired and not on an order on rent; one sent before the planned time must have
    /// no other live booking that is not over, and its booking then starts now. For anyone who works
    /// at the source.
    /// </summary>
    private static Task<Results<Ok<TransferResponse>, ProblemHttpResult, ValidationProblem>> DispatchAsync(
        int id, TransferActionContext context) =>
        context.RunAsync(id, TransferAction.Dispatch, async (transfer, from, _, now) =>
        {
            var ids = transfer.Assets.Select(a => a.AssetId).ToList();
            var bookingIds = transfer.Assets.Select(a => a.BookingId).ToList();
            var assets = await context.Db.Assets().AsNoTracking()
                .Where(a => ids.Contains(a.Id))
                .ToDictionaryAsync(a => a.Id, a => new { a.AssetTag, a.BranchId, a.Status }, context.Ct);
            var onHire = await (
                from u in context.Db.Set<OrderLineAsset>()
                join l in context.Db.Set<OrderLine>() on u.OrderLineId equals l.Id
                join o in context.Db.Set<Order>() on l.OrderId equals o.Id
                where ids.Contains(u.AssetId) && u.PickedUpAt != null && u.ReturnedAt == null && o.Status == OrderStatus.OnRent
                select new { u.AssetId, o.Number }).ToDictionaryAsync(u => u.AssetId, u => u.Number, context.Ct);
            var busyUntil = now >= transfer.DispatchAt
                ? []
                : await context.Db.Bookings().AsNoTracking()
                    .Live(now)
                    .Where(b => ids.Contains(b.AssetId) && !bookingIds.Contains(b.Id) && b.BlockedUntil > now)
                    .GroupBy(b => b.AssetId)
                    .Select(g => new { AssetId = g.Key, Until = g.Max(b => b.BlockedUntil) })
                    .ToDictionaryAsync(b => b.AssetId, b => b.Until, context.Ct);

            var problems = new List<string>();
            foreach (var assetId in ids.OrderBy(i => assets[i].AssetTag, StringComparer.Ordinal))
            {
                var asset = assets[assetId];
                if (asset.BranchId != from.Id)
                {
                    problems.Add($"{asset.AssetTag} is no longer at {from.Code}.");
                }
                else if (asset.Status == AssetStatus.Retired)
                {
                    problems.Add($"{asset.AssetTag} is retired.");
                }
                else if (onHire.TryGetValue(assetId, out var number))
                {
                    problems.Add($"{asset.AssetTag} is on hire on {number}; check it in first.");
                }
                else if (busyUntil.TryGetValue(assetId, out var until))
                {
                    problems.Add(string.Create(
                        CultureInfo.InvariantCulture,
                        $"{asset.AssetTag} is booked until {BranchTime.AtBranch(until, from.TimeZoneId):ddd d MMM HH:mm}; send it then, or at the planned time."));
                }
            }

            if (problems.Count > 0)
            {
                return ApiProblem.Conflict(ErrorCodes.Conflict, "The units cannot be dispatched.", string.Join(" ", problems));
            }

            await context.Availability.StartTransferAsync(bookingIds, now, context.Ct);
            transfer.Status = TransferStatus.InTransit;
            transfer.DispatchedAt = now;
            transfer.DispatchedBy = context.UserId;
            return null;
        });

    /// <summary>
    /// Takes the units in at the destination: they move to it, and their bookings end now, so they
    /// are free there from now on. For anyone who works at the destination.
    /// </summary>
    private static Task<Results<Ok<TransferResponse>, ProblemHttpResult, ValidationProblem>> ReceiveAsync(
        int id, TransferActionContext context) =>
        context.RunAsync(id, TransferAction.Receive, async (transfer, _, to, now) =>
        {
            if (now <= transfer.DispatchedAt)
            {
                return ApiProblem.Conflict(ErrorCodes.InvalidTransition, "The transfer's status does not allow this.", "Receive it after the dispatch time.");
            }

            await context.Availability.EndTransferAsync([.. transfer.Assets.Select(a => a.BookingId)], now, context.Ct);
            await context.Moves.MoveAsync([.. transfer.Assets.Select(a => a.AssetId)], to.Id, context.Ct);
            transfer.Status = TransferStatus.Received;
            transfer.ReceivedAt = now;
            transfer.ReceivedBy = context.UserId;
            return null;
        });

    /// <summary>Cancels a requested transfer and releases its units; the reason is kept.</summary>
    private static Task<Results<Ok<TransferResponse>, ProblemHttpResult, ValidationProblem>> CancelAsync(
        int id, CancelTransferRequest request, TransferActionContext context) =>
        context.RunAsync(id, TransferAction.Cancel, async (transfer, _, _, now) =>
        {
            await context.Availability.ReleaseBookingsAsync([.. transfer.Assets.Select(a => a.BookingId)], context.Ct);
            transfer.Status = TransferStatus.Cancelled;
            transfer.CancelledAt = now;
            transfer.CancelledBy = context.UserId;
            transfer.CancelReason = TransferRules.NoteOf(request.Reason);
            return null;
        });
}

/// <summary>
/// What every transfer action needs, as one scoped service, and the way every action runs: in one
/// transaction, retried as a whole when SQL Server reports a transient failure.
/// </summary>
public sealed class TransferActionContext(
    AppDbContext db,
    IAvailabilityService availability,
    IAssetMoves moves,
    IAuthorizationService authorization,
    ICurrentUser currentUser,
    TimeProvider time,
    IHttpContextAccessor accessor)
{
    private HttpContext Http => accessor.HttpContext ?? throw new InvalidOperationException("Transfer actions run in a request.");

    internal AppDbContext Db => db;

    internal IAvailabilityService Availability => availability;

    internal IAssetMoves Moves => moves;

    internal int UserId => currentUser.UserId ?? throw new InvalidOperationException("A transfer action needs a signed-in user.");

    internal CancellationToken Ct => Http.RequestAborted;

    /// <summary>
    /// Loads the transfer if the user works at either end (else 404), checks that they may take
    /// the action (403), <c>If-Match</c> (428, 412) and the state machine (409
    /// <c>INVALID_TRANSITION</c>), then runs <paramref name="act"/>. A null from it saves and
    /// commits, and moves the transfer to a new version; a problem from it rolls everything back
    /// and is the answer.
    /// </summary>
    internal Task<Results<Ok<TransferResponse>, ProblemHttpResult, ValidationProblem>> RunAsync(
        int id, TransferAction action, Func<Transfer, TransferBranchInfo, TransferBranchInfo, DateTimeOffset, Task<IResult?>> act) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync<Results<Ok<TransferResponse>, ProblemHttpResult, ValidationProblem>>(async () =>
        {
            var http = Http;
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(Ct);
            if (await TransferViews.LoadAsync(db, id, authorization, http.User, Ct) is not var (transfer, from, to))
            {
                return TransferEndpoints.NotFound();
            }

            var permissions = TransferPermissions.For(UserScope.From(http.User), from, to);
            if (!permissions.Allows(action))
            {
                return ApiProblem.Forbidden(TransferPermissions.Forbidden(action));
            }

            if (ETags.CheckIfMatch(http.Request, transfer.RowVersion) is { } versionProblem)
            {
                return versionProblem;
            }

            var now = time.GetUtcNow();
            var today = BranchRules.LocalDate(now, from.TimeZoneId);
            if (TransferStateMachine.Decide(transfer.Status, action, today, transfer.DispatchDate) is TransferTransition.Refused refused)
            {
                return ApiProblem.Conflict(ErrorCodes.InvalidTransition, "The transfer's status does not allow this.", refused.Reason);
            }

            switch (await act(transfer, from, to, now))
            {
                case ProblemHttpResult problem:
                    return problem;
                case null:
                    break;
                default:
                    throw new InvalidOperationException("A transfer action answers with a problem or nothing.");
            }

            await db.SaveChangesAsync(Ct);
            await transaction.CommitAsync(Ct);
            ETags.Write(http.Response, transfer.RowVersion);
            return TypedResults.Ok(await TransferViews.ToResponseAsync(db, transfer, from, to, permissions, now, Ct));
        });
}
