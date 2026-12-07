using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Infrastructure.Errors;
using RentalMimic.Api.Infrastructure.Http;
using RentalMimic.Api.Infrastructure.Security;
using RentalMimic.Api.Modules.Availability;
using RentalMimic.Api.Modules.Branches;
using RentalMimic.Api.Modules.Catalogue;
using RentalMimic.Api.Modules.Customers;
using RentalMimic.Api.Modules.Pricing;

namespace RentalMimic.Api.Modules.Shop;

/// <summary>The rules of a cart (M13).</summary>
public static class ShopCartRules
{
    /// <summary>The most units a cart holds over all its lines.</summary>
    public const int MaxUnits = HoldRules.MaxQuantity;

    /// <summary>How long a cart without a line is kept.</summary>
    public static readonly TimeSpan EmptyLifetime = TimeSpan.FromDays(1);

    /// <summary>A cart's period follows an order's rules; its errors are keyed by the request's names.</summary>
    internal static readonly PeriodFields Period = new("pickupAt", "returnAt", "pickup");
}

/// <summary>A branch as the storefront names it.</summary>
public sealed record ShopBranchRef(string Slug, string Name);

/// <summary>A line's price for the customer: its chargeable time, and its gross, discount and net for the quantity.</summary>
public sealed record CartLinePrice(bool IsHalfDay, int ChargeableDays, Money Gross, Money Discount, Money Net);

/// <summary>
/// A cart line: the product, how many, whether its hold is live and until when (at the branch's
/// offset), and its price for the customer, or none when the cart has no price.
/// </summary>
public sealed record CartLineResponse(
    string Product, string Name, PublicImage? Image, int Quantity, bool Held, DateTimeOffset? HeldUntil, CartLinePrice? Price);

/// <summary>The cart's price for the customer: their discount and own price list (M9), then the tax.</summary>
public sealed record CartPrice(
    Currency Currency, decimal DiscountPercent, Money Gross, Money Discount, Money Subtotal, decimal TaxRate, Money Tax, Money Total);

/// <summary>
/// The whole cart. A login without a cart gets an empty one with no branch, period or version.
/// The times are instants at the branch's offset. <c>price</c> is null when the cart has no line,
/// or when the branch's price list has no rate for one of its products.
/// </summary>
public sealed record CartResponse(
    ShopBranchRef? Branch,
    DateTimeOffset? PickupAt,
    DateTimeOffset? ReturnAt,
    IReadOnlyList<CartLineResponse> Lines,
    int Units,
    CartPrice? Price,
    string? Version);

/// <summary>A signed-in customer login that may book, and its customer.</summary>
internal sealed record ShopBooker(AppUser User, int CustomerId);

/// <summary>A cart's branch, as holding and pricing need it.</summary>
internal sealed record CartBranch(int Id, string Slug, string Name, string TimeZoneId);

/// <summary>A product as a cart line names it.</summary>
internal sealed record CartProduct(int Id, string Slug, string Name);

/// <summary>
/// Carts for the shop's endpoints (M13): who may book, finding and pricing a cart, holding a line,
/// and the answer. Holding runs in the caller's transaction.
/// </summary>
internal sealed class ShopCarts(
    AppDbContext db,
    UserManager<AppUser> users,
    IAvailabilityService availability,
    IPricingService pricing,
    IBranchCalendar calendar)
{
    /// <summary>
    /// The signed-in login and its customer, or the problem: 401 when signed out, 403 until the
    /// email is confirmed, and 403 when the customer is not active.
    /// </summary>
    public async Task<(ShopBooker? Booker, ProblemHttpResult? Problem)> BookerAsync(ClaimsPrincipal principal, CancellationToken ct)
    {
        var user = await users.GetUserAsync(principal);
        if (user is null)
        {
            return (null, ApiProblem.Create(StatusCodes.Status401Unauthorized, ErrorCodes.Unauthenticated, "You are not signed in."));
        }

        if (user.CustomerId is not { } customerId)
        {
            return (null, ApiProblem.Forbidden("Confirm your email address before you book."));
        }

        if (!await db.Customers().AnyAsync(c => c.Id == customerId && c.IsActive, ct))
        {
            return (null, ApiProblem.Forbidden("Your account cannot book online. Please call the branch."));
        }

        return (new ShopBooker(user, customerId), null);
    }

    public Task<Cart?> FindAsync(int userId, CancellationToken ct) =>
        db.Carts().Include(c => c.Lines).SingleOrDefaultAsync(c => c.UserId == userId, ct);

    public Task<CartBranch?> BranchAsync(string slug, CancellationToken ct) =>
        db.Branches().AsNoTracking()
            .Where(b => b.Slug == slug && b.IsActive)
            .Select(b => new CartBranch(b.Id, b.Slug, b.Name, b.TimeZoneId))
            .SingleOrDefaultAsync(ct);

    public Task<CartBranch> BranchAsync(int id, CancellationToken ct) =>
        db.Branches().AsNoTracking()
            .Where(b => b.Id == id)
            .Select(b => new CartBranch(b.Id, b.Slug, b.Name, b.TimeZoneId))
            .SingleAsync(ct);

    /// <summary>A product by its slug: an active one, or with <paramref name="activeOnly"/> false any, as a line may name one since retired.</summary>
    public Task<CartProduct?> ProductAsync(string slug, CancellationToken ct, bool activeOnly = true) =>
        db.Products().AsNoTracking()
            .Where(p => p.Slug == slug && (p.IsActive || !activeOnly))
            .Select(p => new CartProduct(p.Id, p.Slug, p.Name))
            .SingleOrDefaultAsync(ct);

    public Task<CartProduct> ProductAsync(int id, CancellationToken ct) =>
        db.Products().AsNoTracking()
            .Where(p => p.Id == id)
            .Select(p => new CartProduct(p.Id, p.Slug, p.Name))
            .SingleAsync(ct);

    /// <summary>
    /// Checks a branch-local period against an order's rules at the branch: no earlier than now,
    /// at most 365 days ahead, and open at both ends. Returns the instants, or the field errors.
    /// </summary>
    public Task<((DateTimeOffset StartAt, DateTimeOffset EndAt)? Period, Dictionary<string, string[]> Errors)> CheckPeriodAsync(
        CartBranch branch, DateTime pickupAt, DateTime returnAt, DateTimeOffset now, CancellationToken ct) =>
        BookingPeriod.CheckAsync(branch.Id, branch.TimeZoneId, pickupAt, returnAt, ShopCartRules.Period, now, calendar, ct);

    /// <summary>The cart's period on the branch's clock, as requests and pricing give it.</summary>
    public static (DateTime PickupAt, DateTime ReturnAt) LocalPeriod(Cart cart, CartBranch branch) => LocalPeriod(cart, branch.TimeZoneId);

    public static (DateTime PickupAt, DateTime ReturnAt) LocalPeriod(Cart cart, string timeZoneId) =>
        (BranchTime.AtBranch(cart.PickupAt, timeZoneId).DateTime, BranchTime.AtBranch(cart.ReturnAt, timeZoneId).DateTime);

    /// <summary>
    /// Holds the line's units for the cart's branch and period, in the caller's transaction:
    /// releases its last hold, preferring the units it had, and places a new one. The line keeps
    /// its last hold when there are too few units free; the caller decides whether to roll back.
    /// </summary>
    public async Task<AllocationResult> HoldAsync(Cart cart, CartLine line, CancellationToken ct)
    {
        IReadOnlyCollection<int> preferred = [];
        if (line.HoldGroupId is { } last)
        {
            preferred = await db.Bookings()
                .Where(b => b.GroupId == last && b.Status == BookingStatus.Active)
                .Select(b => b.AssetId)
                .ToListAsync(ct);
            await availability.ReleaseAsync(last, ct);
        }

        var result = await availability.AllocateAsync(
            new AllocationRequest(cart.BranchId, line.ProductId, line.Quantity, cart.PickupAt, cart.ReturnAt) { Preferred = preferred },
            BookingKind.Hold,
            ct);
        if (result is AllocationResult.Allocated allocated)
        {
            line.HoldGroupId = allocated.GroupId;
        }

        return result;
    }

    /// <summary>The live hold groups among the lines', with when each runs out.</summary>
    public async Task<Dictionary<Guid, DateTimeOffset>> LiveHoldsAsync(IEnumerable<CartLine> lines, DateTimeOffset now, CancellationToken ct)
    {
        var groups = lines.Where(l => l.HoldGroupId is not null).Select(l => l.HoldGroupId!.Value).ToList();
        if (groups.Count == 0)
        {
            return [];
        }

        var live = await db.Bookings()
            .Where(b => groups.Contains(b.GroupId) && b.Status == BookingStatus.Active && b.ExpiresAt > now)
            .GroupBy(b => b.GroupId)
            .Select(g => new { g.Key, Until = g.Min(b => b.ExpiresAt) })
            .ToListAsync(ct);
        return live.ToDictionary(g => g.Key, g => g.Until!.Value);
    }

    /// <summary>Prices the cart's lines for the customer, as staff would price an order for them now.</summary>
    public Task<QuoteResult> PriceAsync(Cart cart, CartBranch branch, int customerId, CancellationToken ct)
    {
        var (pickupAt, returnAt) = LocalPeriod(cart, branch);
        return pricing.QuoteAsync(
            new QuoteQuery(
                branch.Id, pickupAt, returnAt, [.. cart.Lines.OrderBy(l => l.Id).Select(l => new QuoteLineRequest(l.ProductId, l.Quantity))], customerId),
            ct);
    }

    /// <summary>The answer for a cart, or for none.</summary>
    public async Task<CartResponse> ToResponseAsync(Cart? cart, int customerId, DateTimeOffset now, CancellationToken ct)
    {
        if (cart is null)
        {
            return new CartResponse(null, null, null, [], 0, null, null);
        }

        var branch = await BranchAsync(cart.BranchId, ct);
        var lines = cart.Lines.OrderBy(l => l.Id).ToList();
        var productIds = lines.Select(l => l.ProductId).ToList();
        var products = await db.Products().AsNoTracking()
            .Where(p => productIds.Contains(p.Id))
            .Select(p => new
            {
                p.Id,
                p.Slug,
                p.Name,
                Image = p.Images.OrderBy(i => i.SortOrder)
                    .Select(i => new PublicImage(ProductImageEndpoints.ImageUrlPrefix + i.Key, i.Width, i.Height, i.AltText))
                    .FirstOrDefault(),
            })
            .ToDictionaryAsync(p => p.Id, ct);
        var holds = await LiveHoldsAsync(lines, now, ct);

        Dictionary<int, PricedLine> pricedLines = [];
        CartPrice? price = null;
        if (lines.Count > 0 && await PriceAsync(cart, branch, customerId, ct) is QuoteResult.Priced { Quote: var quote })
        {
            var currency = quote.Currency;
            pricedLines = quote.Quote.Lines.ToDictionary(l => l.ProductId);
            price = new CartPrice(
                currency,
                quote.Customer?.DiscountPercent ?? 0,
                Money.Of(quote.Quote.Gross, currency),
                Money.Of(quote.Quote.Discount, currency),
                Money.Of(quote.Quote.Subtotal, currency),
                quote.TaxRate,
                Money.Of(quote.Quote.Tax, currency),
                Money.Of(quote.Quote.Total, currency));
        }

        return new CartResponse(
            new ShopBranchRef(branch.Slug, branch.Name),
            BranchTime.AtBranch(cart.PickupAt, branch.TimeZoneId),
            BranchTime.AtBranch(cart.ReturnAt, branch.TimeZoneId),
            [.. lines.Select(line =>
            {
                var product = products[line.ProductId];
                DateTimeOffset? heldUntil = line.HoldGroupId is { } group && holds.TryGetValue(group, out var until)
                    ? BranchTime.AtBranch(until, branch.TimeZoneId)
                    : null;
                var linePrice = price is not null && pricedLines.TryGetValue(line.ProductId, out var priced)
                    ? new CartLinePrice(
                        priced.Time.IsHalfDay,
                        priced.Time.Days,
                        Money.Of(priced.Gross, price.Currency),
                        Money.Of(priced.Discount, price.Currency),
                        Money.Of(priced.Net, price.Currency))
                    : null;
                return new CartLineResponse(product.Slug, product.Name, product.Image, line.Quantity, heldUntil is not null, heldUntil, linePrice);
            })],
            lines.Sum(l => l.Quantity),
            price,
            ETags.ToVersion(cart.RowVersion));
    }

    /// <summary>409 <c>NOT_AVAILABLE</c> naming the product, without a count: counts stay internal.</summary>
    public static ProblemHttpResult NotAvailable(CartProduct product) =>
        TypedResults.Problem(
            title: "Not enough units are free for these dates.",
            detail: $"Not enough of the {product.Name} are free at this branch for these dates.",
            statusCode: StatusCodes.Status409Conflict,
            extensions: new Dictionary<string, object?>
            {
                [ApiProblem.CodeKey] = ErrorCodes.NotAvailable,
                ["product"] = product.Slug,
            });
}
