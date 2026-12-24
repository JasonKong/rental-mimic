using FluentValidation;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Infrastructure.Errors;
using RentalMimic.Api.Infrastructure.Http;
using RentalMimic.Api.Infrastructure.Idempotency;
using RentalMimic.Api.Infrastructure.Security;
using RentalMimic.Api.Infrastructure.Validation;
using RentalMimic.Api.Modules.Billing;
using RentalMimic.Api.Modules.Branches;
using RentalMimic.Api.Modules.Catalogue;
using RentalMimic.Api.Modules.Orders;
using RentalMimic.Api.Modules.Payments;
using RentalMimic.Api.Modules.Pricing;

namespace RentalMimic.Api.Modules.Shop;

/// <summary>Places the cart as an order. <c>expectedTotal</c> is the total the customer saw, such as <c>543.38</c>.</summary>
public sealed record PlaceShopOrderRequest(string ExpectedTotal);

public sealed class PlaceShopOrderRequestValidator : AbstractValidator<PlaceShopOrderRequest>
{
    public PlaceShopOrderRequestValidator() =>
        RuleFor(r => r.ExpectedTotal).Must(total => Amounts.ParseOrNull(total) is >= 0)
            .WithMessage("Send the total you saw, such as 543.38.");
}

/// <summary>Where a customer's order is picked up and returned.</summary>
public sealed record ShopOrderBranch(string Slug, string Name, string AddressLine, string City, string Postcode, string Phone);

/// <summary>One line of a customer's order: the product, how many, the chargeable time and the amounts for the quantity.</summary>
public sealed record ShopOrderLine(
    string Product, string Name, int Quantity, bool IsHalfDay, int ChargeableDays, Money Gross, Money Discount, Money Net);

/// <summary>
/// A customer's order as the storefront shows it. The times are instants at the branch's offset.
/// The total is paid at the branch, less the <c>deposit</c> an online order placed from M14 takes
/// (null for any other), and, once it is returned or closed, its <c>settlement</c> (M16). <c>canCancel</c> says whether it can be cancelled online now,
/// <c>cancelUntil</c> until when (for a reserved online order), and <c>cancelReason</c> why not.
/// </summary>
public sealed record ShopOrderResponse(
    string Number,
    OrderStatus Status,
    ShopOrderBranch Branch,
    DateTimeOffset PickupAt,
    DateTimeOffset ReturnAt,
    IReadOnlyList<ShopOrderLine> Lines,
    decimal DiscountPercent,
    Money Gross,
    Money Discount,
    Money Subtotal,
    decimal TaxRate,
    Money Tax,
    Money Total,
    bool CanCancel,
    DateTimeOffset? CancelUntil,
    string? CancelReason,
    DepositResponse? Deposit,
    ShopSettlement? Settlement,
    string Version);

/// <summary>A charge the branch added after the hire, as the customer sees it: no unit tag.</summary>
public sealed record ShopCharge(ChargeType Type, string Description, Money Net, Money Tax, Money Total);

/// <summary>
/// What a returned or closed order comes to (M16): the charges, what was paid by deposit and at
/// the branch and given back, and the balance (positive: the customer owes it; negative: the
/// branch owes it). <c>invoiceNumber</c> is set once the order is closed and invoiced.
/// </summary>
public sealed record ShopSettlement(
    IReadOnlyList<ShopCharge> Charges,
    Money ChargesTotal,
    Money DepositPaid,
    Money PaidAtBranch,
    Money RefundedAtBranch,
    Money Balance,
    Money Credited,
    Money WrittenOff,
    Money Debited,
    string? InvoiceNumber);

/// <summary>One of a customer's orders in their list, with its deposit (M14), if it takes one.</summary>
public sealed record ShopOrderSummary(
    string Number,
    OrderStatus Status,
    ShopBranchRef Branch,
    DateTimeOffset PickupAt,
    DateTimeOffset ReturnAt,
    int Units,
    Money Total,
    DepositResponse? Deposit);

/// <summary>A customer's orders on the storefront (M13), under <c>/api/shop/orders</c>.</summary>
public static class ShopOrderEndpoints
{
    /// <summary>A cart as an order's details: its customer, its period on the branch's clock and its lines.</summary>
    private sealed record CartDetails(int CustomerId, DateTime PickupAt, DateTime ReturnAt, IReadOnlyList<OrderLineRequest> Lines, string? Notes)
        : IOrderDetails;

    public static RouteGroupBuilder MapShopOrders(this RouteGroupBuilder shop)
    {
        var orders = shop.MapGroup("/orders")
            .RequireAuthorization(ShopSession.Policy)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        orders.MapGet("", ListAsync).WithName("ListShopOrders");
        orders.MapGet("/{number}", GetAsync)
            .WithName("GetShopOrder")
            .ProducesProblem(StatusCodes.Status404NotFound);
        orders.MapGet("/{number}/invoice", GetInvoiceAsync)
            .WithName("GetShopOrderInvoice")
            .ProducesProblem(StatusCodes.Status404NotFound);
        orders.MapGet("/{number}/credit-notes", GetCreditNotesAsync)
            .WithName("GetShopOrderCreditNotes")
            .ProducesProblem(StatusCodes.Status404NotFound);
        orders.MapGet("/{number}/debit-notes", GetDebitNotesAsync)
            .WithName("GetShopOrderDebitNotes")
            .ProducesProblem(StatusCodes.Status404NotFound);
        orders.MapPost("/{number}/cancel", CancelAsync)
            .WithName("CancelShopOrder")
            .WithIdempotency<NoRequestBody>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired);
        orders.MapPost("/{number}/deposit", PayDepositAsync)
            .WithName("PayShopOrderDeposit")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
        orders.MapPost("", PlaceAsync)
            .WithName("PlaceShopOrder")
            .WithValidation<PlaceShopOrderRequest>()
            .WithIdempotency<PlaceShopOrderRequest>()
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired);
        return shop;
    }

    /// <summary>
    /// Places the cart as an order, with <c>If-Match</c> on the cart, in one transaction: prices it
    /// for the customer as staff would now, creates the order (<c>Online</c>) and reserves it at
    /// once, converting the cart's live holds and allocating every line, adds its deposit (M14),
    /// queues the confirmation email and deletes the cart. 409 <c>PRICE_CHANGED</c> with the new
    /// total when it differs from <c>expectedTotal</c>, and 409 <c>NOT_AVAILABLE</c> naming the
    /// product, change nothing. Once it is saved, the deposit's checkout session is made, and the
    /// answer has its URL; if the provider cannot be reached, the order stands without one.
    /// </summary>
    private static async Task<Results<Created<ShopOrderResponse>, ProblemHttpResult, ValidationProblem>> PlaceAsync(
        PlaceShopOrderRequest request,
        HttpContext http,
        ShopCarts carts,
        IOrderBooking booking,
        IDeposits deposits,
        ShopEmails emails,
        AppDbContext db,
        TimeProvider time)
    {
        var ct = http.RequestAborted;
        http.Response.Headers.CacheControl = "no-store";
        var (booker, problem) = await carts.BookerAsync(http.User, ct);
        if (booker is null)
        {
            return problem!;
        }

        Payment? deposit = null;
        var placed = await db.Database.CreateExecutionStrategy().ExecuteAsync<Results<Created<ShopOrderResponse>, ProblemHttpResult, ValidationProblem>>(async () =>
        {
            db.ChangeTracker.Clear();
            deposit = null;
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var cart = await carts.FindAsync(booker.User.Id, ct);
            if (cart is null || cart.Lines.Count == 0)
            {
                return ApiProblem.Conflict(ErrorCodes.Conflict, "Your cart is empty.");
            }

            if (ETags.CheckIfMatch(http.Request, cart.RowVersion) is { } versionProblem)
            {
                return versionProblem;
            }

            var now = time.GetUtcNow();
            var branch = await OrderViews.BranchAsync(db, cart.BranchId, ct) ?? throw new InvalidOperationException($"Cart {cart.Id} has no branch.");
            var (pickupAt, returnAt) = ShopCarts.LocalPeriod(cart, branch.TimeZoneId);
            var details = new CartDetails(
                booker.CustomerId,
                pickupAt,
                returnAt,
                [.. cart.Lines.OrderBy(l => l.Id).Select(l => new OrderLineRequest(l.ProductId, l.Quantity))],
                null);
            var priced = await booking.PriceAsync(branch, details, now, now, ct);
            if (priced.Problem is { } noPrice)
            {
                return noPrice;
            }

            if (priced.Errors is { } errors)
            {
                return ApiProblem.Validation(errors);
            }

            var quote = priced.Quote!;
            if (quote.Quote.Total != Amounts.ParseOrNull(request.ExpectedTotal))
            {
                return PriceChanged(Money.Of(quote.Quote.Total, quote.Currency));
            }

            var order = await booking.AddQuoteAsync(branch, details, quote, OrderSource.Online, now, ct);
            var holds = cart.Lines.Where(l => l.HoldGroupId is not null).Select(l => l.HoldGroupId!.Value).ToList();
            if (await booking.ReserveAsync(order, branch, quote, holds, now, ct) is { } unitsShort)
            {
                return ShopCarts.NotAvailable(await carts.ProductAsync(unitsShort.ProductId, ct));
            }

            db.Remove(cart);
            await db.SaveChangesAsync(ct);
            deposit = deposits.Add(order, now);
            await db.SaveChangesAsync(ct);
            var response = await ToResponseAsync(db, order, now, ct);
            emails.QueueOrderConfirmed(booker.User, response);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            ETags.Write(http.Response, order.RowVersion);
            return TypedResults.Created($"/api/shop/orders/{order.Number}", response);
        });
        if (placed.Result is not Created<ShopOrderResponse> { Value: { } order } || deposit is null)
        {
            return placed;
        }

        await deposits.OpenCheckoutAsync(deposit.Id, order.Number, booker.User.Email!, ct);
        var stored = await db.Payments().AsNoTracking().SingleAsync(p => p.Id == deposit.Id, ct);
        var timeZoneId = await db.Branches().Where(b => b.Slug == order.Branch.Slug).Select(b => b.TimeZoneId).SingleAsync(ct);
        return TypedResults.Created(
            $"/api/shop/orders/{order.Number}",
            order with { Deposit = DepositViews.ToResponse(stored, Amounts.ParseOrNull(order.Total.Amount) ?? 0, timeZoneId, time.GetUtcNow()) });
    }

    /// <summary>
    /// The order's deposit with where to pay it (M14): the session made when the order was placed,
    /// or a new one if there was none or it expired. 409 once it can no longer be paid; 404 for an
    /// order without a deposit; 503 <c>PAYMENT_UNAVAILABLE</c> when the provider cannot be reached.
    /// </summary>
    private static async Task<Results<Ok<DepositResponse>, ProblemHttpResult>> PayDepositAsync(
        string number, HttpContext http, ShopCarts carts, IDeposits deposits, AppDbContext db, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        var (booker, problem) = await carts.BookerAsync(http.User, ct);
        if (booker is null)
        {
            return problem!;
        }

        var order = await db.Orders().AsNoTracking()
            .Where(o => o.Number == number && o.CustomerId == booker.CustomerId && o.Status != OrderStatus.Quote)
            .Join(db.Branches(), o => o.BranchId, b => b.Id, (o, b) => new { o.Id, o.Number, b.TimeZoneId })
            .SingleOrDefaultAsync(ct);
        return order is null
            ? NotFound()
            : await deposits.CheckoutAsync(order.Id, order.Number, booker.User.Email!, order.TimeZoneId, ct);
    }

    /// <summary>
    /// The customer's orders, newest pickup first: those placed online and those staff made for
    /// them, but not quotes, which are the staff's drafts.
    /// </summary>
    private static async Task<Results<Ok<List<ShopOrderSummary>>, ProblemHttpResult>> ListAsync(
        HttpContext http, ShopCarts carts, AppDbContext db, TimeProvider time, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        var (booker, problem) = await carts.BookerAsync(http.User, ct);
        if (booker is null)
        {
            return problem!;
        }

        var rows = await db.Orders().AsNoTracking()
            .Where(o => o.CustomerId == booker.CustomerId && o.Status != OrderStatus.Quote)
            .OrderByDescending(o => o.PickupAt).ThenByDescending(o => o.Id)
            .Join(db.Branches(), o => o.BranchId, b => b.Id, (o, b) => new
            {
                o.Id,
                o.Number,
                o.Status,
                Branch = new ShopBranchRef(b.Slug, b.Name),
                b.TimeZoneId,
                o.PickupAt,
                o.ReturnAt,
                Units = o.Lines.Sum(l => l.Quantity),
                o.Total,
                o.Currency,
            })
            .ToListAsync(ct);
        var depositsOf = await DepositViews.ForOrdersAsync(db, [.. rows.Select(o => o.Id)], ct);
        var now = time.GetUtcNow();
        return TypedResults.Ok(rows.Select(o => new ShopOrderSummary(
            o.Number,
            o.Status,
            o.Branch,
            BranchTime.AtBranch(o.PickupAt, o.TimeZoneId),
            BranchTime.AtBranch(o.ReturnAt, o.TimeZoneId),
            o.Units,
            Money.Of(o.Total, o.Currency),
            depositsOf.TryGetValue(o.Id, out var deposit) ? DepositViews.ToResponse(deposit, o.Total, o.TimeZoneId, now) : null)).ToList());
    }

    /// <summary>One of the customer's orders; another customer's, a quote or an unknown number is 404.</summary>
    private static async Task<Results<Ok<ShopOrderResponse>, ProblemHttpResult>> GetAsync(
        string number, HttpContext http, ShopCarts carts, AppDbContext db, TimeProvider time, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        var (booker, problem) = await carts.BookerAsync(http.User, ct);
        if (booker is null)
        {
            return problem!;
        }

        if (await FindAsync(db, booker, number, ct) is not { } order)
        {
            return NotFound();
        }

        var response = await ToResponseAsync(db, order, time.GetUtcNow(), ct);
        ETags.Write(http.Response, order.RowVersion);
        return TypedResults.Ok(response);
    }

    /// <summary>The invoice of one of the customer's orders (M16); another customer's order, or one with no invoice, is 404.</summary>
    private static async Task<Results<Ok<InvoiceResponse>, ProblemHttpResult>> GetInvoiceAsync(
        string number, HttpContext http, ShopCarts carts, AppDbContext db, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        var (booker, problem) = await carts.BookerAsync(http.User, ct);
        if (booker is null)
        {
            return problem!;
        }

        var order = await db.Orders().AsNoTracking()
            .Where(o => o.Number == number && o.CustomerId == booker.CustomerId && o.Status != OrderStatus.Quote)
            .Join(db.Branches(), o => o.BranchId, b => b.Id, (o, b) => new { o.Id, b.TimeZoneId })
            .SingleOrDefaultAsync(ct);
        if (order is null || await InvoiceViews.ForOrderAsync(db, order.Id, order.TimeZoneId, ct) is not { } invoice)
        {
            return InvoiceViews.NotFound();
        }

        return TypedResults.Ok(invoice);
    }

    /// <summary>The credit notes of one of the customer's invoiced orders (M21), newest first; 404 as for the invoice.</summary>
    private static async Task<Results<Ok<IReadOnlyList<CreditNoteResponse>>, ProblemHttpResult>> GetCreditNotesAsync(
        string number, HttpContext http, ShopCarts carts, AppDbContext db, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        var (booker, problem) = await carts.BookerAsync(http.User, ct);
        if (booker is null)
        {
            return problem!;
        }

        var order = await db.Orders().AsNoTracking()
            .Where(o => o.Number == number && o.CustomerId == booker.CustomerId && o.Status != OrderStatus.Quote)
            .Join(db.Branches(), o => o.BranchId, b => b.Id, (o, b) => new { o.Id, b.TimeZoneId })
            .SingleOrDefaultAsync(ct);
        if (order is null || await CreditNoteViews.ForCustomerAsync(db, order.Id, order.TimeZoneId, ct) is not { } notes)
        {
            return InvoiceViews.NotFound();
        }

        return TypedResults.Ok(notes);
    }

    /// <summary>The debit notes of one of the customer's invoiced orders (M22), newest first; 404 as for the invoice.</summary>
    private static async Task<Results<Ok<IReadOnlyList<DebitNoteResponse>>, ProblemHttpResult>> GetDebitNotesAsync(
        string number, HttpContext http, ShopCarts carts, AppDbContext db, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        var (booker, problem) = await carts.BookerAsync(http.User, ct);
        if (booker is null)
        {
            return problem!;
        }

        var order = await db.Orders().AsNoTracking()
            .Where(o => o.Number == number && o.CustomerId == booker.CustomerId && o.Status != OrderStatus.Quote)
            .Join(db.Branches(), o => o.BranchId, b => b.Id, (o, b) => new { o.Id, b.TimeZoneId })
            .SingleOrDefaultAsync(ct);
        if (order is null || await db.Invoices().AsNoTracking().SingleOrDefaultAsync(i => i.OrderId == order.Id, ct) is not { } invoice)
        {
            return InvoiceViews.NotFound();
        }

        return TypedResults.Ok(await DebitNoteViews.ListAsync(db, invoice, order.TimeZoneId, withIssuer: false, ct));
    }

    /// <summary>
    /// Cancels a reserved online order with <c>If-Match</c>, while <see cref="OnlineCancelRule"/>
    /// allows it: its units are released, the <c>Cancelled</c> event is written and an email is
    /// queued. Later, or for an order staff made, the answer is 409 <c>INVALID_TRANSITION</c>
    /// saying to call the branch.
    /// </summary>
    private static Task<Results<Ok<ShopOrderResponse>, ProblemHttpResult>> CancelAsync(
        string number, HttpContext http, ShopCarts carts, IOrderBooking booking, ShopEmails emails, AppDbContext db, TimeProvider time) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync<Results<Ok<ShopOrderResponse>, ProblemHttpResult>>(async () =>
        {
            var ct = http.RequestAborted;
            http.Response.Headers.CacheControl = "no-store";
            db.ChangeTracker.Clear();
            var (booker, problem) = await carts.BookerAsync(http.User, ct);
            if (booker is null)
            {
                return problem!;
            }

            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            if (await FindAsync(db, booker, number, ct, tracked: true) is not { } order)
            {
                return NotFound();
            }

            if (ETags.CheckIfMatch(http.Request, order.RowVersion) is { } versionProblem)
            {
                return versionProblem;
            }

            var now = time.GetUtcNow();
            if (OnlineCancelRule.Decide(order.Status, order.Source, order.PickupAt, now) is { Allowed: false } refused)
            {
                return ApiProblem.Conflict(ErrorCodes.InvalidTransition, "This order cannot be cancelled online.", refused.Reason);
            }

            await booking.CancelAsync(order, "Cancelled online.", now, ct);
            await db.SaveChangesAsync(ct);
            var response = await ToResponseAsync(db, order, now, ct);
            emails.QueueOrderCancelled(booker.User, response);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            ETags.Write(http.Response, order.RowVersion);
            return TypedResults.Ok(response);
        });

    /// <summary>The customer's order by its number, with its lines and their units; never a quote.</summary>
    private static Task<Order?> FindAsync(AppDbContext db, ShopBooker booker, string number, CancellationToken ct, bool tracked = false)
    {
        var orders = tracked ? db.Orders() : db.Orders().AsNoTracking();
        return orders
            .Include(o => o.Lines).ThenInclude(l => l.Assets)
            .AsSplitQuery()
            .SingleOrDefaultAsync(o => o.Number == number && o.CustomerId == booker.CustomerId && o.Status != OrderStatus.Quote, ct);
    }

    private static ProblemHttpResult NotFound() => ApiProblem.NotFound("The order");

    /// <summary>The order as the customer sees it: no unit tags, no price lists, no staff notes.</summary>
    internal static async Task<ShopOrderResponse> ToResponseAsync(AppDbContext db, Order order, DateTimeOffset now, CancellationToken ct)
    {
        var branch = await db.Branches().AsNoTracking()
            .Where(b => b.Id == order.BranchId)
            .Select(b => new { Branch = new ShopOrderBranch(b.Slug, b.Name, b.AddressLine, b.City, b.Postcode, b.Phone), b.TimeZoneId })
            .SingleAsync(ct);
        var productIds = order.Lines.Select(l => l.ProductId).ToList();
        var products = await db.Products().AsNoTracking()
            .Where(p => productIds.Contains(p.Id))
            .Select(p => new { p.Id, p.Slug, p.Name })
            .ToDictionaryAsync(p => p.Id, ct);
        var currency = order.Currency;
        var cancel = OnlineCancelRule.Decide(order.Status, order.Source, order.PickupAt, now);
        var deposit = await db.Payments().AsNoTracking().SingleOrDefaultAsync(p => p.OrderId == order.Id, ct);
        return new ShopOrderResponse(
            order.Number,
            order.Status,
            branch.Branch,
            BranchTime.AtBranch(order.PickupAt, branch.TimeZoneId),
            BranchTime.AtBranch(order.ReturnAt, branch.TimeZoneId),
            [.. order.Lines.OrderBy(l => l.Id).Select(l => new ShopOrderLine(
                products[l.ProductId].Slug,
                products[l.ProductId].Name,
                l.Quantity,
                l.IsHalfDay,
                l.ChargeableDays,
                Money.Of(l.Gross, currency),
                Money.Of(l.Discount, currency),
                Money.Of(l.Net, currency)))],
            order.DiscountPercent,
            Money.Of(order.Gross, currency),
            Money.Of(order.Discount, currency),
            Money.Of(order.Subtotal, currency),
            order.TaxRate,
            Money.Of(order.Tax, currency),
            Money.Of(order.Total, currency),
            cancel.Allowed,
            cancel.Until is { } until ? BranchTime.AtBranch(until, branch.TimeZoneId) : null,
            cancel.Reason,
            deposit is null ? null : DepositViews.ToResponse(deposit, order.Total, branch.TimeZoneId, now),
            order.Status is OrderStatus.Returned or OrderStatus.Closed ? await SettlementOfAsync(db, order, ct) : null,
            ETags.ToVersion(order.RowVersion));
    }

    private static async Task<ShopSettlement> SettlementOfAsync(AppDbContext db, Order order, CancellationToken ct)
    {
        var figures = await SettlementViews.FiguresAsync(db, order, ct);
        Money M(decimal amount) => Money.Of(amount, order.Currency);
        return new ShopSettlement(
            [.. figures.Charges.Select(c => new ShopCharge(c.Charge.Type, c.Charge.Description, M(c.Charge.Net), M(c.Charge.Tax), M(c.Charge.Total)))],
            M(figures.Charges.Sum(c => c.Charge.Total)),
            M(figures.Deposit is { Status: PaymentStatus.Paid } ? figures.Deposit.Amount : 0m),
            M(figures.Taken),
            M(figures.GivenBack),
            M(figures.Balance),
            M(figures.Credited),
            M(figures.WrittenOff),
            M(figures.Debited),
            figures.InvoiceNumber);
    }

    /// <summary>409 <c>PRICE_CHANGED</c> with the total the order would have now.</summary>
    private static ProblemHttpResult PriceChanged(Money total) =>
        TypedResults.Problem(
            title: "The price has changed.",
            detail: $"The total is now {total.Amount} {total.Currency}. Check it and place the order again.",
            statusCode: StatusCodes.Status409Conflict,
            extensions: new Dictionary<string, object?>
            {
                [ApiProblem.CodeKey] = ErrorCodes.PriceChanged,
                ["total"] = total,
            });
}
