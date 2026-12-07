using FluentValidation;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Infrastructure.Errors;
using RentalMimic.Api.Infrastructure.Http;
using RentalMimic.Api.Infrastructure.Security;
using RentalMimic.Api.Infrastructure.Validation;
using RentalMimic.Api.Modules.Auth;
using RentalMimic.Api.Modules.Customers;

namespace RentalMimic.Api.Modules.Shop;

/// <summary>The details a customer keeps themselves: their name and phone, which are the customer's.</summary>
public sealed record UpdateShopMeRequest(string Name, string? Phone);

public sealed class UpdateShopMeRequestValidator : AbstractValidator<UpdateShopMeRequest>
{
    public UpdateShopMeRequestValidator()
    {
        RuleFor(r => r.Name).Must(name => !string.IsNullOrWhiteSpace(name)).WithMessage("Enter your name.");
        RuleFor(r => r.Name.Trim()).MaximumLength(100).WithMessage("Use at most 100 characters.")
            .OverridePropertyName(nameof(UpdateShopMeRequest.Name))
            .When(r => r.Name is not null);
        RuleFor(r => r.Phone!.Trim()).MaximumLength(30).WithMessage("Use at most 30 characters.")
            .Matches(@"^[0-9 +()\-]*\z").WithMessage("Use digits, spaces and + ( ) - only.")
            .OverridePropertyName(nameof(UpdateShopMeRequest.Phone))
            .When(r => !string.IsNullOrWhiteSpace(r.Phone));
    }
}

public sealed record ChangeShopPasswordRequest(string CurrentPassword, string NewPassword);

public sealed class ChangeShopPasswordRequestValidator : AbstractValidator<ChangeShopPasswordRequest>
{
    public ChangeShopPasswordRequestValidator()
    {
        RuleFor(r => r.CurrentPassword).NotEmpty().WithMessage("Enter your current password.");
        RuleFor(r => r.NewPassword).NotEmpty().WithMessage("Choose a new password.");
    }
}

public sealed record CloseShopAccountRequest(string Password);

public sealed class CloseShopAccountRequestValidator : AbstractValidator<CloseShopAccountRequest>
{
    public CloseShopAccountRequestValidator()
    {
        RuleFor(r => r.Password).NotEmpty().WithMessage("Enter your password.");
    }
}

/// <summary>A signed-in customer's own account on the storefront (M12), under <c>/api/shop/me</c>.</summary>
public static class ShopProfile
{
    public static RouteGroupBuilder MapShopProfile(this RouteGroupBuilder shop)
    {
        var me = shop.MapGroup("/me").RequireAuthorization(ShopSession.Policy);

        me.MapGet("", GetAsync)
            .WithName("GetShopMe");

        me.MapPut("", UpdateAsync)
            .WithName("UpdateShopMe")
            .WithValidation<UpdateShopMeRequest>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired);

        me.MapPut("/password", ChangePasswordAsync)
            .WithName("ChangeShopPassword")
            .WithValidation<ChangeShopPasswordRequest>()
            .RequireRateLimiting(RateLimits.SignIn)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

        me.MapPost("/close", CloseAsync)
            .WithName("CloseShopAccount")
            .WithValidation<CloseShopAccountRequest>()
            .RequireRateLimiting(RateLimits.SignIn)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
        return shop;
    }

    /// <summary>The account, with the customer's version as the ETag once there is a customer.</summary>
    private static async Task<Results<Ok<ShopMeResponse>, ProblemHttpResult>> GetAsync(
        HttpContext http, UserManager<AppUser> users, AppDbContext db, CancellationToken ct)
    {
        var user = await users.GetUserAsync(http.User);
        return user is null ? NotSignedIn() : await RespondAsync(user, db, http.Response, ct);
    }

    /// <summary>
    /// Changes the customer's name and phone, with <c>If-Match</c> on the customer: staff may be
    /// changing the same customer in the back office. A login whose email is not confirmed has no
    /// customer yet, and gets a 403.
    /// </summary>
    private static async Task<Results<Ok<ShopMeResponse>, ProblemHttpResult>> UpdateAsync(
        UpdateShopMeRequest request, HttpContext http, UserManager<AppUser> users, AppDbContext db, CancellationToken ct)
    {
        var user = await users.GetUserAsync(http.User);
        if (user is null)
        {
            return NotSignedIn();
        }

        var customer = user.CustomerId is { } id ? await db.Customers().SingleOrDefaultAsync(c => c.Id == id, ct) : null;
        if (customer is null)
        {
            return ApiProblem.Forbidden("Confirm your email address before you change your details.");
        }

        if (ETags.CheckIfMatch(http.Request, customer.RowVersion) is { } versionProblem)
        {
            return versionProblem;
        }

        customer.Name = request.Name.Trim();
        customer.Phone = string.IsNullOrWhiteSpace(request.Phone) ? null : request.Phone.Trim();
        await db.SaveChangesAsync(ct);
        return await RespondAsync(user, db, http.Response, ct);
    }

    /// <summary>
    /// Sets a new password once the current one is given. The login's other sessions end with the
    /// new security stamp; this one is signed in again with it.
    /// </summary>
    private static async Task<Results<NoContent, ProblemHttpResult, ValidationProblem>> ChangePasswordAsync(
        ChangeShopPasswordRequest request,
        HttpContext http,
        UserManager<AppUser> users,
        SignInManager<AppUser> signIn,
        AuditLog audit,
        CancellationToken ct)
    {
        var user = await users.GetUserAsync(http.User);
        if (user is null)
        {
            return NotSignedIn();
        }

        var result = await audit.ChangeAsync(
            () => users.ChangePasswordAsync(user, request.CurrentPassword, request.NewPassword),
            () => new AuditDraft(AuditKind.PasswordChanged, user.Id, "Changed the password on the storefront.", ActorUserId: user.Id),
            ct);
        if (!result.Succeeded)
        {
            return result.Errors.Any(e => e.Code == nameof(IdentityErrorDescriber.PasswordMismatch))
                ? ApiProblem.Validation("currentPassword", "This is not your current password.")
                : ApiProblem.Validation(new Dictionary<string, string[]>
                {
                    ["newPassword"] = [.. result.Errors.Select(e => e.Description).Distinct()],
                });
        }

        await ShopSession.SignInAsync(http, user, signIn.Options);
        return TypedResults.NoContent();
    }

    /// <summary>
    /// Closes the account once the password is given: the login is disabled and marked closed, its
    /// sessions end, and this one is signed out. The customer and its orders stay. Only staff can
    /// open it again (M12, back office).
    /// </summary>
    private static async Task<Results<NoContent, ProblemHttpResult, ValidationProblem>> CloseAsync(
        CloseShopAccountRequest request,
        HttpContext http,
        UserManager<AppUser> users,
        AuditLog audit,
        TimeProvider time,
        CancellationToken ct)
    {
        var user = await users.GetUserAsync(http.User);
        if (user is null)
        {
            return NotSignedIn();
        }

        if (!await users.CheckPasswordAsync(user, request.Password))
        {
            return ApiProblem.Validation("password", "This is not your password.");
        }

        Check(await audit.ChangeAsync(
            () =>
            {
                user.IsActive = false;
                user.ClosedAt = time.GetUtcNow();
                return users.UpdateSecurityStampAsync(user);
            },
            () => new AuditDraft(AuditKind.CustomerClosed, user.Id, "Closed the account on the storefront.", ActorUserId: user.Id),
            ct));
        await ShopSession.SignOutAsync(http);
        return TypedResults.NoContent();
    }

    private static async Task<Ok<ShopMeResponse>> RespondAsync(AppUser user, AppDbContext db, HttpResponse response, CancellationToken ct)
    {
        if (user.CustomerId is { } id
            && await db.Customers().AsNoTracking().Where(c => c.Id == id).Select(c => c.RowVersion).SingleOrDefaultAsync(ct) is { } version)
        {
            ETags.Write(response, version);
        }

        return TypedResults.Ok(await ShopAccountEndpoints.ToMeAsync(user, db, ct));
    }

    private static ProblemHttpResult NotSignedIn() =>
        ApiProblem.Create(StatusCodes.Status401Unauthorized, ErrorCodes.Unauthenticated, "You are not signed in.");

    private static void Check(IdentityResult result)
    {
        if (!result.Succeeded)
        {
            throw new InvalidOperationException(string.Join(" ", result.Errors.Select(e => e.Description)));
        }
    }
}
