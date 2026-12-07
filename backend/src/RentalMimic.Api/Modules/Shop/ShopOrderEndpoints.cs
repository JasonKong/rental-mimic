using FluentValidation;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Infrastructure.Errors;
using RentalMimic.Api.Infrastructure.Http;
using RentalMimic.Api.Infrastructure.Idempotency;
using RentalMimic.Api.Infrastructure.Security;
using RentalMimic.Api.Infrastructure.Validation;
using RentalMimic.Api.Modules.Branches;
using RentalMimic.Api.Modules.Catalogue;
using RentalMimic.Api.Modules.Orders;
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
/// The total is paid at the branch.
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
    string Version);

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
    /// once, converting the cart's live holds and allocating every line, queues the confirmation
    /// email and deletes the cart. 409 <c>PRICE_CHANGED</c> with the new total when it differs from
    /// <c>expectedTotal</c>, and 409 <c>NOT_AVAILABLE</c> naming the product, change nothing.
    /// </summary>
    private static Task<Results<Created<ShopOrderResponse>, ProblemHttpResult, ValidationProblem>> PlaceAsync(
        PlaceShopOrderRequest request,
        HttpContext http,
        ShopCarts carts,
        IOrderBooking booking,
        ShopEmails emails,
        AppDbContext db,
        TimeProvider time) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync<Results<Created<ShopOrderResponse>, ProblemHttpResult, ValidationProblem>>(async () =>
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
            var response = await ToResponseAsync(db, order, ct);
            emails.QueueOrderConfirmed(booker.User, response);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            ETags.Write(http.Response, order.RowVersion);
            return TypedResults.Created($"/api/shop/orders/{order.Number}", response);
        });

    /// <summary>The order as the customer sees it: no unit tags, no price lists, no staff notes.</summary>
    internal static async Task<ShopOrderResponse> ToResponseAsync(AppDbContext db, Order order, CancellationToken ct)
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
            ETags.ToVersion(order.RowVersion));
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
