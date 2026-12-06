using System.Globalization;
using FluentValidation;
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
using RentalMimic.Api.Modules.Pricing;

namespace RentalMimic.Api.Modules.Orders;

/// <summary>Confirms a quote. <c>holdGroupIds</c> are holds the caller placed for it, to convert into the order's bookings.</summary>
public sealed record ConfirmOrderRequest(IReadOnlyList<Guid>? HoldGroupIds = null);

/// <summary>Cancels a quote or a reserved order, with an optional reason.</summary>
public sealed record CancelOrderRequest(string? Reason = null);

public sealed class ConfirmOrderRequestValidator : AbstractValidator<ConfirmOrderRequest>
{
    public ConfirmOrderRequestValidator() =>
        RuleFor(c => c.HoldGroupIds).Must(ids => ids is null || ids.Count <= OrderRules.MaxLines)
            .WithMessage($"Send at most {OrderRules.MaxLines} holds.");
}

public sealed class CancelOrderRequestValidator : AbstractValidator<CancelOrderRequest>
{
    public const int MaxReasonLength = 200;

    public CancelOrderRequestValidator() =>
        RuleFor(c => c.Reason).MaximumLength(MaxReasonLength).WithMessage($"Use at most {MaxReasonLength} characters.");
}

/// <summary>
/// The actions that move an order on. Each one needs <c>If-Match</c>, accepts
/// <c>Idempotency-Key</c>, is refused with 409 <c>INVALID_TRANSITION</c> when the order's status
/// or dates do not allow it, and writes an event in the same transaction as its change.
/// </summary>
public static class OrderActionEndpoints
{
    public static RouteGroupBuilder MapOrderActions(this RouteGroupBuilder api)
    {
        var orders = api.MapGroup("/orders").WithTags("Orders");

        orders.MapPut("/{id:int}", EditAsync)
            .WithName("UpdateOrder")
            .WithValidation<UpdateOrderRequest>()
            .WithIdempotency<UpdateOrderRequest>()
            .Action();
        orders.MapPost("/{id:int}/confirm", ConfirmAsync)
            .WithName("ConfirmOrder")
            .WithValidation<ConfirmOrderRequest>()
            .WithIdempotency<ConfirmOrderRequest>()
            .Action();
        orders.MapPost("/{id:int}/cancel", CancelAsync)
            .WithName("CancelOrder")
            .WithValidation<CancelOrderRequest>()
            .WithIdempotency<CancelOrderRequest>()
            .Action();

        return api;
    }

    internal static RouteHandlerBuilder Action(this RouteHandlerBuilder builder) =>
        builder.WritesETag()
            .RequiresIfMatch()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

    /// <summary>
    /// Changes a quote or a reserved order: the customer, the period, the lines and the notes.
    /// It is priced again with the list that applies on the pickup date. A quote is valid for
    /// 14 days again. A reserved order gives up its units and is allocated again, preferring the
    /// same units, in the same transaction; if any line cannot be allocated, nothing changes.
    /// </summary>
    private static Task<Results<Ok<OrderResponse>, ProblemHttpResult, ValidationProblem>> EditAsync(
        int id, UpdateOrderRequest request, OrderActionContext context) =>
        context.RunAsync(id, OrderAction.Edit, async (order, branch, now) =>
        {
            var priced = await OrderEndpoints.PriceAsync(
                context.Pricing, context.Calendar, branch, request.CustomerId, request, now, Earlier(order.PickupAt, now), context.Ct);
            if ((priced.Problem ?? (IResult?)Validation(priced.Errors)) is { } problem)
            {
                return problem;
            }

            order.Notes = OrderEndpoints.NotesOf(request.Notes);
            if (order.Status == OrderStatus.Quote)
            {
                OrderPricing.Reprice(order, priced.Quote!, request.PickupAt, request.ReturnAt);
                order.QuoteValidUntil = OrderStateMachine.QuoteValidUntil(BranchRules.LocalDate(now, branch.TimeZoneId));
                order.Events.Add(context.Event(OrderEventType.Edited, order.Status, order.Status, now, new(Total: OrderPricing.TotalOf(order))));
                return null;
            }

            var previous = order.Lines.ToDictionary(l => l.ProductId, l => l.Assets.Select(a => a.AssetId).ToList());
            await context.Availability.ReleaseBookingsAsync([.. order.Lines.SelectMany(l => l.Assets).Select(a => a.BookingId)], context.Ct);
            foreach (var line in order.Lines)
            {
                line.Assets.Clear();
            }

            OrderPricing.Reprice(order, priced.Quote!, request.PickupAt, request.ReturnAt);
            if (await AllocateAsync(context, order, branch, previous) is { } notAvailable)
            {
                return notAvailable;
            }

            order.Events.Add(context.Event(
                OrderEventType.Edited, order.Status, order.Status, now, new(Total: OrderPricing.TotalOf(order), Units: await TagsAsync(context, order))));
            return null;
        });

    /// <summary>
    /// Confirms a quote that is still valid and whose pickup date has not passed. It is priced
    /// again with the list that applies now, and units are allocated for every line in one
    /// transaction. Holds the caller placed at this branch for the order's products are
    /// converted: they are released and their units preferred. Holds that have expired, or that
    /// someone else placed, are left as they are. 409 <c>NOT_AVAILABLE</c> leaves the order a quote.
    /// </summary>
    private static Task<Results<Ok<OrderResponse>, ProblemHttpResult, ValidationProblem>> ConfirmAsync(
        int id, ConfirmOrderRequest request, OrderActionContext context) =>
        context.RunAsync(id, OrderAction.Confirm, async (order, branch, now) =>
        {
            var (localPickup, localReturn) = OrderPricing.LocalPeriod(order, branch.TimeZoneId);
            var details = new UpdateOrderRequest(
                order.CustomerId, localPickup, localReturn, [.. order.Lines.Select(l => new OrderLineRequest(l.ProductId, l.Quantity))], order.Notes);
            var priced = await OrderEndpoints.PriceAsync(
                context.Pricing, context.Calendar, branch, order.CustomerId, details, now, Earlier(order.PickupAt, now), context.Ct);
            if ((priced.Problem ?? (IResult?)Validation(priced.Errors)) is { } problem)
            {
                return problem;
            }

            var held = await ConvertHoldsAsync(context, order, branch, request.HoldGroupIds ?? [], now);
            OrderPricing.Reprice(order, priced.Quote!, localPickup, localReturn);
            if (await AllocateAsync(context, order, branch, held) is { } notAvailable)
            {
                return notAvailable;
            }

            order.Status = OrderStatus.Reserved;
            order.Events.Add(context.Event(
                OrderEventType.Confirmed, OrderStatus.Quote, OrderStatus.Reserved, now, new(Total: OrderPricing.TotalOf(order), Units: await TagsAsync(context, order))));
            return null;
        });

    /// <summary>Cancels a quote or a reserved order; a reserved order's units are released.</summary>
    private static Task<Results<Ok<OrderResponse>, ProblemHttpResult, ValidationProblem>> CancelAsync(
        int id, CancelOrderRequest request, OrderActionContext context) =>
        context.RunAsync(id, OrderAction.Cancel, async (order, _, now) =>
        {
            await context.Availability.ReleaseBookingsAsync([.. order.Lines.SelectMany(l => l.Assets).Select(a => a.BookingId)], context.Ct);
            var from = order.Status;
            order.Status = OrderStatus.Cancelled;
            order.Events.Add(context.Event(
                OrderEventType.Cancelled, from, OrderStatus.Cancelled, now, new(Reason: OrderEndpoints.NotesOf(request.Reason))));
            return null;
        });

    private static DateTimeOffset Earlier(DateTimeOffset a, DateTimeOffset b) => a < b ? a : b;

    private static ValidationProblem? Validation(Dictionary<string, string[]>? errors) =>
        errors is null ? null : ApiProblem.Validation(errors);

    /// <summary>
    /// Releases the caller's live holds among <paramref name="groupIds"/> at the order's branch
    /// for the order's products, and returns their units by product, to be preferred.
    /// </summary>
    private static async Task<Dictionary<int, List<int>>> ConvertHoldsAsync(
        OrderActionContext context, Order order, OrderBranchInfo branch, IReadOnlyList<Guid> groupIds, DateTimeOffset now)
    {
        if (groupIds.Count == 0)
        {
            return [];
        }

        var userId = context.CurrentUser.UserId;
        var products = order.Lines.Select(l => l.ProductId).ToList();
        var ids = groupIds.Distinct().ToList();
        var holds = await (
            from b in context.Db.Bookings()
            join a in context.Db.Assets() on b.AssetId equals a.Id
            where ids.Contains(b.GroupId)
                && b.Kind == BookingKind.Hold
                && b.Status == BookingStatus.Active
                && b.ExpiresAt > now
                && b.CreatedBy == userId
                && a.BranchId == branch.Id
                && products.Contains(a.ProductId)
            select new { b.GroupId, AssetId = a.Id, a.ProductId }).ToListAsync(context.Ct);
        foreach (var group in holds.Select(h => h.GroupId).Distinct())
        {
            await context.Availability.ReleaseAsync(group, context.Ct);
        }

        return holds.GroupBy(h => h.ProductId).ToDictionary(g => g.Key, g => g.Select(h => h.AssetId).ToList());
    }

    /// <summary>
    /// Saves the order, so new lines have IDs, then allocates every line's units for the order's
    /// period, preferring <paramref name="preferred"/>. Returns 409 <c>NOT_AVAILABLE</c> for the
    /// first line that cannot have its units; the caller's transaction is then rolled back.
    /// </summary>
    private static async Task<ProblemHttpResult?> AllocateAsync(
        OrderActionContext context, Order order, OrderBranchInfo branch, Dictionary<int, List<int>> preferred)
    {
        await context.Db.SaveChangesAsync(context.Ct);
        foreach (var line in order.Lines.OrderBy(l => l.Id))
        {
            var result = await context.Availability.AllocateAsync(
                new AllocationRequest(branch.Id, line.ProductId, line.Quantity, order.PickupAt, order.ReturnAt)
                {
                    Preferred = preferred.GetValueOrDefault(line.ProductId) ?? [],
                    OrderLineId = line.Id,
                },
                BookingKind.Order,
                context.Ct);
            switch (result)
            {
                case AllocationResult.Allocated allocated:
                    line.Assets.AddRange(allocated.Assets.Select(a => new OrderLineAsset { AssetId = a.AssetId, BookingId = a.BookingId }));
                    break;
                case AllocationResult.NotAvailable notAvailable:
                    var sku = await context.Db.Products().Where(p => p.Id == line.ProductId).Select(p => p.Sku).SingleAsync(context.Ct);
                    return NotAvailable(sku, line.ProductId, line.Quantity, notAvailable.Free);
                default:
                    throw new InvalidOperationException("Unknown allocation result.");
            }
        }

        return null;
    }

    internal static async Task<IReadOnlyList<string>> TagsAsync(OrderActionContext context, Order order)
    {
        var ids = order.Lines.SelectMany(l => l.Assets).Select(a => a.AssetId).ToList();
        return await context.Db.Assets().Where(a => ids.Contains(a.Id)).OrderBy(a => a.AssetTag).Select(a => a.AssetTag).ToListAsync(context.Ct);
    }

    internal static ProblemHttpResult NotAvailable(string sku, int productId, int wanted, int free) =>
        TypedResults.Problem(
            title: "Not enough units are free for this period.",
            detail: free == 0
                ? $"No {sku} is free."
                : string.Create(CultureInfo.InvariantCulture, $"Only {free} of the {wanted} {sku} asked for {(free == 1 ? "is" : "are")} free."),
            statusCode: StatusCodes.Status409Conflict,
            extensions: new Dictionary<string, object?>
            {
                [ApiProblem.CodeKey] = ErrorCodes.NotAvailable,
                ["productId"] = productId,
                ["free"] = free,
            });
}

/// <summary>
/// What every order action needs, as one scoped service, and the way every action runs: in one
/// transaction, retried as a whole when SQL Server reports a transient failure.
/// </summary>
public sealed class OrderActionContext(
    AppDbContext db,
    IAvailabilityService availability,
    IPricingService pricing,
    IBranchCalendar calendar,
    IAuthorizationService authorization,
    IAssetRepairs repairs,
    ICurrentUser currentUser,
    TimeProvider time,
    IHttpContextAccessor accessor)
{
    private HttpContext Http => accessor.HttpContext ?? throw new InvalidOperationException("Order actions run in a request.");

    internal AppDbContext Db => db;

    internal IAvailabilityService Availability => availability;

    internal IPricingService Pricing => pricing;

    internal IBranchCalendar Calendar => calendar;

    internal IAssetRepairs Repairs => repairs;

    internal ICurrentUser CurrentUser => currentUser;

    internal CancellationToken Ct => Http.RequestAborted;

    internal OrderEvent Event(OrderEventType type, OrderStatus from, OrderStatus to, DateTimeOffset at, OrderEventData? data) =>
        OrderEndpoints.Event(type, from, to, at, currentUser, data);

    /// <summary>
    /// Loads the order in the user's scope (else 404), checks <c>If-Match</c> (428, 412) and the
    /// state machine (409 <c>INVALID_TRANSITION</c>), then runs <paramref name="act"/>. A null
    /// from it saves and commits, and always moves the order to a new version; a problem from it
    /// rolls everything back and is the answer.
    /// </summary>
    internal Task<Results<Ok<OrderResponse>, ProblemHttpResult, ValidationProblem>> RunAsync(
        int id, OrderAction action, Func<Order, OrderBranchInfo, DateTimeOffset, Task<IResult?>> act) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync<Results<Ok<OrderResponse>, ProblemHttpResult, ValidationProblem>>(async () =>
        {
            var http = Http;
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(Ct);
            if (await OrderViews.LoadAsync(db, id, authorization, http.User, Ct) is not var (order, branch))
            {
                return OrderEndpoints.NotFound();
            }

            if (ETags.CheckIfMatch(http.Request, order.RowVersion) is { } versionProblem)
            {
                return versionProblem;
            }

            var now = time.GetUtcNow();
            if (OrderStateMachine.Decide(order.Status, action, OrderViews.DatesOf(order, branch, now)) is OrderTransition.Refused refused)
            {
                return ApiProblem.Conflict(ErrorCodes.InvalidTransition, "The order's status does not allow this.", refused.Reason);
            }

            switch (await act(order, branch, now))
            {
                case ProblemHttpResult problem:
                    return problem;
                case ValidationProblem validation:
                    return validation;
                case null:
                    break;
                default:
                    throw new InvalidOperationException("An order action answers with a problem or nothing.");
            }

            // Every action changes the order's version, even one that only adds an event, so a
            // client holding the old version cannot act on what it has not seen.
            db.Entry(order).Property(o => o.UpdatedAt).IsModified = true;
            await db.SaveChangesAsync(Ct);
            await transaction.CommitAsync(Ct);
            ETags.Write(http.Response, order.RowVersion);
            return TypedResults.Ok(await OrderViews.ToResponseAsync(db, order, branch, now, Ct));
        });
}
