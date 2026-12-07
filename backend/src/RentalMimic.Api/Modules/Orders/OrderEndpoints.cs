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
using RentalMimic.Api.Modules.Customers;
using RentalMimic.Api.Modules.Pricing;

namespace RentalMimic.Api.Modules.Orders;

/// <summary>
/// Orders belong to a branch. Staff work with their home branch's orders, region managers with
/// their region's, admins with all; an order outside the user's scope answers 404, and lists
/// never include one.
/// </summary>
public static class OrderEndpoints
{
    /// <summary>
    /// The most customers the order list's text search passes to SQL Server as a list of ids; a
    /// term that matches more is searched through a subquery instead.
    /// </summary>
    public const int MaxSearchCustomers = 1000;

    public static RouteGroupBuilder MapOrders(this RouteGroupBuilder api)
    {
        var orders = api.MapGroup("/orders").WithTags("Orders");

        orders.MapGet("", ListAsync).WithName("ListOrders").ProducesValidationProblem();
        orders.MapPost("", CreateAsync)
            .WithName("CreateOrder")
            .WithValidation<CreateOrderRequest>()
            .WithIdempotency<CreateOrderRequest>()
            .WritesETag()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);
        orders.MapGet("/{id:int}", GetAsync).WithName("GetOrder").WritesETag().ProducesProblem(StatusCodes.Status404NotFound);
        orders.MapGet("/{id:int}/events", ListEventsAsync).WithName("ListOrderEvents").ProducesProblem(StatusCodes.Status404NotFound);
        orders.MapGet("/{id:int}/availability", GetAvailabilityAsync)
            .WithName("GetOrderAvailability")
            .ProducesProblem(StatusCodes.Status404NotFound);

        return api;
    }

    /// <summary>
    /// Orders by pickup date, latest first. <c>from</c> and <c>to</c> are branch-local pickup
    /// dates; <c>q</c> matches part of the order number or the customer's code or name.
    /// </summary>
    private static async Task<Results<Ok<PagedResult<OrderSummary>>, ValidationProblem>> ListAsync(
        [Description("Only this branch's orders.")] int? branchId,
        [Description("Only orders in this status.")] OrderStatus? status,
        [Description("Only this customer's orders.")] int? customerId,
        [Description("Only orders picked up on or after this branch-local date, yyyy-MM-dd.")] DateOnly? from,
        [Description("Only orders picked up on or before this branch-local date, yyyy-MM-dd.")] DateOnly? to,
        [Description("Part of an order number, or of a customer code or name; case does not matter.")] string? q,
        [Description("Page number, from 1. Values out of range are clamped.")] int? page,
        [Description("Items per page, 1 to 100, default 20. Values out of range are clamped.")] int? pageSize,
        AppDbContext db,
        ClaimsPrincipal user,
        CancellationToken ct)
    {
        if (from is { } start && to is { } end && end < start)
        {
            return ApiProblem.Validation("to", "End on or after the start.");
        }

        var orders = OrderViews.InScope(db, user);
        if (branchId is { } branch)
        {
            orders = orders.Where(o => o.BranchId == branch);
        }

        if (status is { } wanted)
        {
            orders = orders.Where(o => o.Status == wanted);
        }

        if (customerId is { } customer)
        {
            orders = orders.Where(o => o.CustomerId == customer);
        }

        if (from is { } fromDate)
        {
            orders = orders.Where(o => o.PickupDate >= fromDate);
        }

        if (to is { } toDate)
        {
            orders = orders.Where(o => o.PickupDate <= toDate);
        }

        if (!string.IsNullOrWhiteSpace(q))
        {
            // Customers are few and orders many. The matching customers are found first and passed
            // as a list, so SQL Server tests each order's own number and customer, which the
            // pickup-date index holds: a term that matches few orders reads that index once. With
            // the customers as a subquery, it read every order and looked up its customer, 1.3 s on
            // the large seed (M7). A list is limited by SQL Server's 2,100 parameters, so a term
            // that matches more than MaxSearchCustomers customers keeps the subquery.
            var term = q.Trim();
            var matching = db.Set<Customer>().Where(c => c.Code.Contains(term) || c.Name.Contains(term)).Select(c => c.Id);
            var customers = await matching.Take(MaxSearchCustomers + 1).ToListAsync(ct);
            orders = customers.Count <= MaxSearchCustomers
                ? orders.Where(o => o.Number.Contains(term) || customers.Contains(o.CustomerId))
                : orders.Where(o => o.Number.Contains(term) || matching.Contains(o.CustomerId));
        }

        var rows =
            from o in orders
            join b in db.Set<Branch>() on o.BranchId equals b.Id
            join c in db.Set<Customer>() on o.CustomerId equals c.Id
            select new { Order = o, BranchCode = b.Code, b.TimeZoneId, CustomerCode = c.Code, CustomerName = c.Name };

        var paged = await rows
            .OrderByDescending(r => r.Order.PickupDate)
            .ThenByDescending(r => r.Order.Id)
            .Select(r => new
            {
                r.Order.Id,
                r.Order.Number,
                r.Order.Status,
                r.Order.BranchId,
                r.BranchCode,
                r.TimeZoneId,
                r.Order.CustomerId,
                r.CustomerCode,
                r.CustomerName,
                r.Order.PickupAt,
                r.Order.ReturnAt,
                r.Order.QuoteValidUntil,
                r.Order.Total,
                r.Order.Currency,
            })
            .ToPagedResultAsync(page, pageSize, ct);

        return TypedResults.Ok(new PagedResult<OrderSummary>(
            [.. paged.Items.Select(o => new OrderSummary(
                o.Id,
                o.Number,
                o.Status,
                o.BranchId,
                o.BranchCode,
                o.CustomerId,
                o.CustomerCode,
                o.CustomerName,
                BranchTime.AtBranch(o.PickupAt, o.TimeZoneId),
                BranchTime.AtBranch(o.ReturnAt, o.TimeZoneId),
                o.QuoteValidUntil,
                Money.Of(o.Total, o.Currency)))],
            paged.Page,
            paged.PageSize,
            paged.Total));
    }

    /// <summary>
    /// Saves a quote: priced with the price list that applies on the pickup date, holding no
    /// units, and valid until 14 days after today at the branch. The period must start and end
    /// while the branch is open. Staff create orders at their home branch, region managers in
    /// their region, admins anywhere.
    /// </summary>
    private static async Task<Results<Created<OrderResponse>, ProblemHttpResult, ValidationProblem>> CreateAsync(
        CreateOrderRequest request,
        AppDbContext db,
        IPricingService pricing,
        IBranchCalendar calendar,
        IAuthorizationService authorization,
        ClaimsPrincipal user,
        ICurrentUser currentUser,
        TimeProvider time,
        HttpResponse response,
        CancellationToken ct)
    {
        var branch = await OrderViews.BranchAsync(db, request.BranchId, ct);
        if (branch is null)
        {
            return ApiProblem.Validation("branchId", "Choose a branch.");
        }

        if (!await authorization.IsAllowedAsync(user, branch.Ref, Policies.WorkAtBranch))
        {
            return ApiProblem.Forbidden("You can create orders only at a branch where you work.");
        }

        var now = time.GetUtcNow();
        var priced = await PriceAsync(pricing, calendar, branch, request.CustomerId, request, now, now, ct);
        if (priced.Problem is { } problem)
        {
            return problem;
        }

        if (priced.Errors is { } errors)
        {
            return ApiProblem.Validation(errors);
        }

        var order = new Order
        {
            Number = OrderNumber.For(branch.Code, await db.NextOrderNumberAsync(ct)),
            BranchId = branch.Id,
            Status = OrderStatus.Quote,
            QuoteValidUntil = OrderStateMachine.QuoteValidUntil(BranchRules.LocalDate(now, branch.TimeZoneId)),
            Notes = NotesOf(request.Notes),
        };
        OrderPricing.Reprice(order, priced.Quote!, request.PickupAt, request.ReturnAt);
        order.Events.Add(Event(OrderEventType.Created, null, OrderStatus.Quote, now, currentUser, new(Total: OrderPricing.TotalOf(order))));
        db.Add(order);
        await db.SaveChangesAsync(ct);

        ETags.Write(response, order.RowVersion);
        return TypedResults.Created($"/api/orders/{order.Id}", await OrderViews.ToResponseAsync(db, order, branch, now, ct));
    }

    private static async Task<Results<Ok<OrderResponse>, ProblemHttpResult>> GetAsync(
        int id,
        AppDbContext db,
        IAuthorizationService authorization,
        ClaimsPrincipal user,
        TimeProvider time,
        HttpResponse response,
        CancellationToken ct)
    {
        if (await OrderViews.LoadAsync(db, id, authorization, user, ct, tracked: false) is not var (order, branch))
        {
            return NotFound();
        }

        ETags.Write(response, order.RowVersion);
        return TypedResults.Ok(await OrderViews.ToResponseAsync(db, order, branch, time.GetUtcNow(), ct));
    }

    /// <summary>What happened to the order, oldest first.</summary>
    private static async Task<Results<Ok<List<OrderEventResponse>>, ProblemHttpResult>> ListEventsAsync(
        int id,
        AppDbContext db,
        IAuthorizationService authorization,
        ClaimsPrincipal user,
        CancellationToken ct)
    {
        if (await OrderViews.LoadAsync(db, id, authorization, user, ct, tracked: false) is not var (_, branch))
        {
            return NotFound();
        }

        var events = await (
            from e in db.OrderEvents().AsNoTracking()
            join u in db.Users on e.By equals u.Id
            where e.OrderId == id
            orderby e.At, e.Id
            select new { Event = e, u.DisplayName }).ToListAsync(ct);

        return TypedResults.Ok(events.Select(e => new OrderEventResponse(
            e.Event.Id,
            e.Event.Type,
            e.Event.FromStatus,
            e.Event.ToStatus,
            BranchTime.AtBranch(e.Event.At, branch.TimeZoneId),
            e.Event.By,
            e.DisplayName,
            e.Event.Data is { } data ? OrderJson.Read<OrderEventData>(data) : null)).ToList());
    }

    /// <summary>
    /// Units in service and units free for one product at the order's branch, as
    /// <c>GET /api/availability</c> counts them, with the order's own units counted as free: saving
    /// an edit gives them up and allocates again, preferring the same units. The edit form shows these.
    /// </summary>
    private static async Task<Results<Ok<AvailabilityResponse>, ValidationProblem, ProblemHttpResult>> GetAvailabilityAsync(
        int id,
        [Description("The product.")] int productId,
        [Description("The start, in the branch's local time without an offset, such as 2027-03-01T08:00.")] DateTime from,
        [Description("The end, in the branch's local time without an offset.")] DateTime to,
        AppDbContext db,
        IAvailabilityService availability,
        IAuthorizationService authorization,
        ClaimsPrincipal user,
        CancellationToken ct)
    {
        if (await OrderViews.LoadAsync(db, id, authorization, user, ct, tracked: false) is not var (order, branch))
        {
            return NotFound();
        }

        var errors = new Dictionary<string, string[]>();
        var query = new AvailabilityQuery(branch.Id, productId, from, to)
        {
            IgnoredBookingIds = [.. order.Lines.SelectMany(l => l.Assets).Select(a => a.BookingId)],
        };
        return await availability.CountAsync(query, errors, ct) is { } counts
            ? TypedResults.Ok(counts)
            : ApiProblem.Validation(errors);
    }

    internal static ProblemHttpResult NotFound() => ApiProblem.NotFound("The order");

    internal static string? NotesOf(string? notes) => string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();

    internal static OrderEvent Event(
        OrderEventType type, OrderStatus? from, OrderStatus to, DateTimeOffset at, ICurrentUser currentUser, OrderEventData? data) =>
        Event(type, from, to, at, currentUser.UserId ?? throw new InvalidOperationException("An order event needs a signed-in user."), data);

    internal static OrderEvent Event(OrderEventType type, OrderStatus? from, OrderStatus to, DateTimeOffset at, int by, OrderEventData? data) => new()
    {
        Type = type,
        FromStatus = from,
        ToStatus = to,
        At = at,
        By = by,
        Data = data is null ? null : OrderJson.Write(data),
    };

    /// <summary>A priced quote for an order's details, or the field errors or problem that stop it.</summary>
    internal sealed record PriceResult(PricedQuote? Quote, Dictionary<string, string[]>? Errors, ProblemHttpResult? Problem);

    /// <summary>
    /// Checks the period at the branch (not in the past, in opening hours) and prices the lines
    /// with the price list that applies on the pickup date. A pickup before
    /// <paramref name="pickupNotBefore"/> is refused; an edit passes the order's own pickup, so
    /// a reserved order picked up today can still change its return.
    /// </summary>
    internal static async Task<PriceResult> PriceAsync(
        IPricingService pricing,
        IBranchCalendar calendar,
        OrderBranchInfo branch,
        int customerId,
        IOrderDetails details,
        DateTimeOffset now,
        DateTimeOffset pickupNotBefore,
        CancellationToken ct)
    {
        var (period, errors) = await BookingPeriod.CheckAsync(
            branch.Id,
            branch.TimeZoneId,
            details.PickupAt,
            details.ReturnAt,
            OrderRules.Period,
            pickupNotBefore < now ? pickupNotBefore : now,
            branch.IsActive ? calendar : null,
            ct);
        var result = await pricing.QuoteAsync(
            OrderPricing.QueryFor(branch.Id, customerId, details.PickupAt, details.ReturnAt, details.Lines), ct);
        switch (result)
        {
            case QuoteResult.Invalid invalid:
                foreach (var (field, messages) in invalid.Errors)
                {
                    errors.TryAdd(field, messages);
                }

                return new(null, errors, null);
            case QuoteResult.NoPrice noPrice:
                return period is null
                    ? new(null, errors, null)
                    : new(null, null, ApiProblem.Create(
                        StatusCodes.Status422UnprocessableEntity, ErrorCodes.NoPrice, "There is no price for this order.", noPrice.Detail));
            case QuoteResult.Priced priced:
                return period is null ? new(null, errors, null) : new(priced.Quote, null, null);
            default:
                throw new InvalidOperationException($"Unknown quote result {result}.");
        }
    }
}
