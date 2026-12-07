using FluentValidation;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Infrastructure.Errors;
using RentalMimic.Api.Infrastructure.Http;
using RentalMimic.Api.Infrastructure.Security;
using RentalMimic.Api.Infrastructure.Validation;
using RentalMimic.Api.Modules.Availability;
using RentalMimic.Api.Modules.Branches;

namespace RentalMimic.Api.Modules.Shop;

/// <summary>
/// The cart's branch and period, in the branch's local time in whole minutes without an offset.
/// Every line is held again for them.
/// </summary>
public sealed record SetCartRequest(string Branch, DateTime PickupAt, DateTime ReturnAt);

/// <summary>
/// A product and how many to add. The branch and the period come with the cart's first line;
/// after that they may be left out, and if given must be the cart's.
/// </summary>
public sealed record AddCartLineRequest(string Product, int Quantity, string? Branch = null, DateTime? PickupAt = null, DateTime? ReturnAt = null);

/// <summary>A line's new quantity.</summary>
public sealed record UpdateCartLineRequest(int Quantity);

public sealed class SetCartRequestValidator : AbstractValidator<SetCartRequest>
{
    public SetCartRequestValidator()
    {
        RuleFor(r => r.Branch).NotEmpty().WithMessage("Choose a branch.");
        RuleFor(r => r.PickupAt).Must(BranchTime.IsLocalMinute).WithMessage(HoldRules.LocalTimeMessage);
        RuleFor(r => r.ReturnAt).Cascade(CascadeMode.Stop)
            .Must(BranchTime.IsLocalMinute).WithMessage(HoldRules.LocalTimeMessage)
            .GreaterThan(r => r.PickupAt).WithMessage("Return after the pickup.")
            .Must((r, end) => end - r.PickupAt <= TimeSpan.FromDays(HoldRules.MaxDays)).WithMessage($"Cover at most {HoldRules.MaxDays} days.");
    }
}

public sealed class AddCartLineRequestValidator : AbstractValidator<AddCartLineRequest>
{
    public AddCartLineRequestValidator()
    {
        RuleFor(r => r.Product).NotEmpty().WithMessage("Choose a product.");
        RuleFor(r => r.Quantity).InclusiveBetween(1, ShopCartRules.MaxUnits).WithMessage($"Add 1 to {ShopCartRules.MaxUnits} units.");
        RuleFor(r => r.PickupAt!.Value).Must(BranchTime.IsLocalMinute).WithMessage(HoldRules.LocalTimeMessage)
            .OverridePropertyName(nameof(AddCartLineRequest.PickupAt))
            .When(r => r.PickupAt is not null);
        RuleFor(r => r.ReturnAt!.Value).Cascade(CascadeMode.Stop)
            .Must(BranchTime.IsLocalMinute).WithMessage(HoldRules.LocalTimeMessage)
            .Must((r, end) => r.PickupAt is not { } start || end > start).WithMessage("Return after the pickup.")
            .Must((r, end) => r.PickupAt is not { } start || end - start <= TimeSpan.FromDays(HoldRules.MaxDays))
            .WithMessage($"Cover at most {HoldRules.MaxDays} days.")
            .OverridePropertyName(nameof(AddCartLineRequest.ReturnAt))
            .When(r => r.ReturnAt is not null);
    }
}

public sealed class UpdateCartLineRequestValidator : AbstractValidator<UpdateCartLineRequest>
{
    public UpdateCartLineRequestValidator() =>
        RuleFor(r => r.Quantity).InclusiveBetween(1, ShopCartRules.MaxUnits).WithMessage($"Choose 1 to {ShopCartRules.MaxUnits} units.");
}

/// <summary>
/// A signed-in customer's cart (M13), under <c>/api/shop/cart</c>, for a login whose email is
/// confirmed and whose customer is active. Every answer is the whole cart, with its version as the
/// <c>ETag</c>, and is never cached. Each change holds units, so changes count towards a limit
/// per login.
/// </summary>
public static class ShopCartEndpoints
{
    private delegate Task<IResult?> CartChange(ShopBooker booker, Cart? cart, DateTimeOffset now, CancellationToken ct);

    public static RouteGroupBuilder MapShopCart(this RouteGroupBuilder shop)
    {
        var cart = shop.MapGroup("/cart")
            .RequireAuthorization(ShopSession.Policy)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        cart.MapGet("", GetAsync).WithName("GetShopCart");
        cart.MapPut("", SetAsync)
            .WithName("SetShopCart")
            .WithValidation<SetCartRequest>()
            .Changes()
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired);
        cart.MapPost("/lines", AddLineAsync)
            .WithName("AddShopCartLine")
            .WithValidation<AddCartLineRequest>()
            .Changes();
        cart.MapPut("/lines/{product}", UpdateLineAsync)
            .WithName("UpdateShopCartLine")
            .WithValidation<UpdateCartLineRequest>()
            .Changes();
        cart.MapDelete("/lines/{product}", RemoveLineAsync)
            .WithName("RemoveShopCartLine")
            .Changes();
        cart.MapPost("/hold", HoldAgainAsync)
            .WithName("HoldShopCart")
            .Changes();
        return shop;
    }

    private static RouteHandlerBuilder Changes(this RouteHandlerBuilder builder) =>
        builder
            .AddEndpointFilter<CartLimitFilter>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

    /// <summary>The cart, or an empty one when the login has none.</summary>
    private static async Task<Results<Ok<CartResponse>, ProblemHttpResult>> GetAsync(
        HttpContext http, ShopCarts carts, TimeProvider time, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        var (booker, problem) = await carts.BookerAsync(http.User, ct);
        if (booker is null)
        {
            return problem!;
        }

        var cart = await carts.FindAsync(booker.User.Id, ct);
        return Respond(http, await carts.ToResponseAsync(cart, booker.CustomerId, time.GetUtcNow(), ct));
    }

    /// <summary>
    /// Moves the cart to another branch or period, with <c>If-Match</c>. Every line is held again
    /// in one transaction; if any cannot be, nothing changes and the answer is 409
    /// <c>NOT_AVAILABLE</c> naming the product.
    /// </summary>
    private static Task<Results<Ok<CartResponse>, ProblemHttpResult, ValidationProblem>> SetAsync(
        SetCartRequest request, HttpContext http, ShopCarts carts, AppDbContext db, TimeProvider time) =>
        ChangeAsync(http, carts, db, time, async (_, cart, now, ct) =>
        {
            if (cart is null)
            {
                return ApiProblem.NotFound("The cart");
            }

            if (ETags.CheckIfMatch(http.Request, cart.RowVersion) is { } versionProblem)
            {
                return versionProblem;
            }

            if (await carts.BranchAsync(request.Branch, ct) is not { } branch)
            {
                return ApiProblem.Validation("branch", "Choose a branch.");
            }

            var (period, errors) = await carts.CheckPeriodAsync(branch, request.PickupAt, request.ReturnAt, now, ct);
            if (period is not var (pickupAt, returnAt))
            {
                return ApiProblem.Validation(errors);
            }

            (cart.BranchId, cart.PickupAt, cart.ReturnAt) = (branch.Id, pickupAt, returnAt);
            foreach (var line in cart.Lines.OrderBy(l => l.Id))
            {
                if (await carts.HoldAsync(cart, line, ct) is AllocationResult.NotAvailable)
                {
                    return ShopCarts.NotAvailable(await carts.ProductAsync(line.ProductId, ct));
                }
            }

            return null;
        });

    /// <summary>
    /// Adds a product, or adds to its line, and holds the line at once. 409 <c>NOT_AVAILABLE</c>
    /// when too few units are free; the cart stays as it was.
    /// </summary>
    private static Task<Results<Ok<CartResponse>, ProblemHttpResult, ValidationProblem>> AddLineAsync(
        AddCartLineRequest request, HttpContext http, ShopCarts carts, AppDbContext db, TimeProvider time) =>
        ChangeAsync(http, carts, db, time, async (booker, cart, now, ct) =>
        {
            var errors = new Dictionary<string, string[]>();
            var product = await carts.ProductAsync(request.Product, ct);
            if (product is null)
            {
                errors["product"] = ["Choose a product."];
            }

            CartBranch? branch;
            DateTime pickupAt, returnAt;
            if (cart is null || cart.Lines.Count == 0)
            {
                branch = request.Branch is { } slug ? await carts.BranchAsync(slug, ct) : null;
                if (branch is null)
                {
                    errors["branch"] = ["Choose a branch."];
                }

                if (request.PickupAt is null)
                {
                    errors["pickupAt"] = ["Choose a pickup."];
                }

                if (request.ReturnAt is null)
                {
                    errors["returnAt"] = ["Choose a return."];
                }

                if (errors.Count > 0)
                {
                    return ApiProblem.Validation(errors);
                }

                (pickupAt, returnAt) = (request.PickupAt!.Value, request.ReturnAt!.Value);
            }
            else
            {
                branch = await carts.BranchAsync(cart.BranchId, ct);
                (pickupAt, returnAt) = ShopCarts.LocalPeriod(cart, branch);
                if ((request.Branch is { } slug && slug != branch.Slug)
                    || (request.PickupAt is { } pickup && pickup != pickupAt)
                    || (request.ReturnAt is { } @return && @return != returnAt))
                {
                    errors["branch"] = ["Your cart is for another branch or other dates. Change the cart's first."];
                }

                if (errors.Count > 0)
                {
                    return ApiProblem.Validation(errors);
                }
            }

            var (period, periodErrors) = await carts.CheckPeriodAsync(branch!, pickupAt, returnAt, now, ct);
            if (period is not var (startAt, endAt))
            {
                return ApiProblem.Validation(periodErrors);
            }

            if (cart is null)
            {
                cart = new Cart { UserId = booker.User.Id };
                db.Add(cart);
            }
            else
            {
                Touch(db, cart);
            }

            (cart.BranchId, cart.PickupAt, cart.ReturnAt) = (branch!.Id, startAt, endAt);
            var line = cart.Lines.SingleOrDefault(l => l.ProductId == product!.Id);
            var quantity = (line?.Quantity ?? 0) + request.Quantity;
            if (cart.Lines.Where(l => l != line).Sum(l => l.Quantity) + quantity > ShopCartRules.MaxUnits)
            {
                return ApiProblem.Validation("quantity", $"A cart holds at most {ShopCartRules.MaxUnits} units.");
            }

            if (line is null)
            {
                line = new CartLine { ProductId = product!.Id };
                cart.Lines.Add(line);
            }

            line.Quantity = quantity;
            return await carts.HoldAsync(cart, line, ct) is AllocationResult.NotAvailable ? ShopCarts.NotAvailable(product!) : null;
        });

    /// <summary>Changes a line's quantity and holds it again; 409 <c>NOT_AVAILABLE</c> leaves it as it was.</summary>
    private static Task<Results<Ok<CartResponse>, ProblemHttpResult, ValidationProblem>> UpdateLineAsync(
        string product, UpdateCartLineRequest request, HttpContext http, ShopCarts carts, AppDbContext db, TimeProvider time) =>
        ChangeAsync(http, carts, db, time, async (_, cart, now, ct) =>
        {
            if (await LineAsync(carts, cart, product, ct) is not var (line, item))
            {
                return NotInCart();
            }

            if (cart!.Lines.Where(l => l != line).Sum(l => l.Quantity) + request.Quantity > ShopCartRules.MaxUnits)
            {
                return ApiProblem.Validation("quantity", $"A cart holds at most {ShopCartRules.MaxUnits} units.");
            }

            var branch = await carts.BranchAsync(cart.BranchId, ct);
            var (pickupAt, returnAt) = ShopCarts.LocalPeriod(cart, branch);
            var (period, errors) = await carts.CheckPeriodAsync(branch, pickupAt, returnAt, now, ct);
            if (period is null)
            {
                return ApiProblem.Validation(errors);
            }

            Touch(db, cart);
            line.Quantity = request.Quantity;
            return await carts.HoldAsync(cart, line, ct) is AllocationResult.NotAvailable ? ShopCarts.NotAvailable(item) : null;
        });

    /// <summary>Removes a line and releases its hold.</summary>
    private static Task<Results<Ok<CartResponse>, ProblemHttpResult, ValidationProblem>> RemoveLineAsync(
        string product, HttpContext http, ShopCarts carts, AppDbContext db, IAvailabilityService availability, TimeProvider time) =>
        ChangeAsync(http, carts, db, time, async (_, cart, _, ct) =>
        {
            if (await LineAsync(carts, cart, product, ct) is not var (line, _))
            {
                return NotInCart();
            }

            if (line.HoldGroupId is { } group)
            {
                await availability.ReleaseAsync(group, ct);
            }

            Touch(db, cart!);
            cart!.Lines.Remove(line);
            db.Remove(line);
            return null;
        });

    /// <summary>
    /// Holds again every line whose hold has run out. A line that cannot be held keeps its
    /// quantity and shows as not held, so the customer can change the dates or remove it.
    /// </summary>
    private static Task<Results<Ok<CartResponse>, ProblemHttpResult, ValidationProblem>> HoldAgainAsync(
        HttpContext http, ShopCarts carts, AppDbContext db, TimeProvider time) =>
        ChangeAsync(http, carts, db, time, async (_, cart, now, ct) =>
        {
            if (cart is null)
            {
                return ApiProblem.NotFound("The cart");
            }

            var branch = await carts.BranchAsync(cart.BranchId, ct);
            var (pickupAt, returnAt) = ShopCarts.LocalPeriod(cart, branch);
            var (period, errors) = await carts.CheckPeriodAsync(branch, pickupAt, returnAt, now, ct);
            if (period is null)
            {
                return ApiProblem.Validation(errors);
            }

            Touch(db, cart);
            var live = await carts.LiveHoldsAsync(cart.Lines, now, ct);
            foreach (var line in cart.Lines.OrderBy(l => l.Id).Where(l => l.HoldGroupId is not { } group || !live.ContainsKey(group)))
            {
                await carts.HoldAsync(cart, line, ct);
            }

            return null;
        });

    /// <summary>
    /// How many times a change runs when other changes of the same cart save first. A login's cart
    /// changes are limited to 30 a minute, so this many are never all lost to one another.
    /// </summary>
    private const int RaceAttempts = 10;

    /// <summary>
    /// Runs a change in one transaction, retried as a whole on a transient failure: the login
    /// must be able to book; a problem from the change rolls everything back and is the answer.
    /// The cart's version moves with every change that saves.
    /// <para>
    /// Changes of one cart sent at once (M13-11) each read the cart before the others save. The
    /// one that saves second finds the cart's version moved, or inserts a cart or a line the first
    /// has just inserted, which their unique indexes refuse; it is then rolled back and run again
    /// on the cart as it is now, so every change applies in turn and none answers 500.
    /// </para>
    /// </summary>
    private static Task<Results<Ok<CartResponse>, ProblemHttpResult, ValidationProblem>> ChangeAsync(
        HttpContext http, ShopCarts carts, AppDbContext db, TimeProvider time, CartChange change) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync<Results<Ok<CartResponse>, ProblemHttpResult, ValidationProblem>>(async () =>
        {
            http.Response.Headers.CacheControl = "no-store";
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    return await ChangeOnceAsync(http, carts, db, time, change);
                }
                catch (DbUpdateException exception) when (IsRace(exception))
                {
                    if (attempt == RaceAttempts)
                    {
                        return ApiProblem.Conflict(ErrorCodes.Conflict, "Your cart changed at the same moment. Try again.");
                    }
                }
            }
        });

    /// <summary>Another change of the same cart saved first: a moved version, or a cart or line it inserted too.</summary>
    private static bool IsRace(DbUpdateException exception) =>
        exception is DbUpdateConcurrencyException || DbErrors.IsUniqueViolation(exception);

    private static async Task<Results<Ok<CartResponse>, ProblemHttpResult, ValidationProblem>> ChangeOnceAsync(
        HttpContext http, ShopCarts carts, AppDbContext db, TimeProvider time, CartChange change)
    {
        var ct = http.RequestAborted;
        db.ChangeTracker.Clear();
        var (booker, problem) = await carts.BookerAsync(http.User, ct);
        if (booker is null)
        {
            return problem!;
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var now = time.GetUtcNow();
        switch (await change(booker, await carts.FindAsync(booker.User.Id, ct), now, ct))
        {
            case ProblemHttpResult refused:
                return refused;
            case ValidationProblem invalid:
                return invalid;
            case null:
                break;
            default:
                throw new InvalidOperationException("A cart change answers with a problem or nothing.");
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        db.ChangeTracker.Clear();
        return Respond(http, await carts.ToResponseAsync(await carts.FindAsync(booker.User.Id, ct), booker.CustomerId, now, ct));
    }

    private static Ok<CartResponse> Respond(HttpContext http, CartResponse cart)
    {
        if (cart.Version is { } version)
        {
            ETags.Write(http.Response, Convert.FromBase64String(version));
        }

        return TypedResults.Ok(cart);
    }

    /// <summary>Marks the cart changed, so it is saved with a new version.</summary>
    private static void Touch(AppDbContext db, Cart cart) => db.Entry(cart).Property(c => c.UpdatedAt).IsModified = true;

    private static async Task<(CartLine Line, CartProduct Product)?> LineAsync(ShopCarts carts, Cart? cart, string slug, CancellationToken ct)
    {
        if (cart is null || await carts.ProductAsync(slug, ct, activeOnly: false) is not { } product)
        {
            return null;
        }

        return cart.Lines.SingleOrDefault(l => l.ProductId == product.Id) is { } line ? (line, product) : null;
    }

    private static ProblemHttpResult NotInCart() => ApiProblem.NotFound("The product in your cart");
}
