using FluentValidation;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Infrastructure.Errors;
using RentalMimic.Api.Infrastructure.Security;
using RentalMimic.Api.Infrastructure.Validation;
using RentalMimic.Api.Modules.Auth;
using RentalMimic.Api.Modules.Customers;

namespace RentalMimic.Api.Modules.Shop;

/// <summary>A login with two-factor sign-in (M22) sends its code, or a recovery code, with the password.</summary>
public sealed record ShopLoginRequest(string Email, string Password, string? Code = null, string? RecoveryCode = null);

public sealed class ShopLoginRequestValidator : AbstractValidator<ShopLoginRequest>
{
    public ShopLoginRequestValidator()
    {
        RuleFor(r => r.Email).NotEmpty().WithMessage("Enter your email address.")
            .EmailAddress().WithMessage("Enter a valid email address.");
        RuleFor(r => r.Password).NotEmpty().WithMessage("Enter your password.");
        RuleFor(r => r.RecoveryCode).Empty().WithMessage("Send a code or a recovery code, not both.")
            .When(r => !string.IsNullOrWhiteSpace(r.Code));
    }
}

/// <summary>
/// The signed-in customer login as the storefront shows it. The name and phone are the
/// customer's once the email is confirmed and the login belongs to one, and the ones given at
/// registration until then.
/// </summary>
public sealed record ShopMeResponse(string Email, bool EmailConfirmed, string Name, string? Phone, int? CustomerId);

/// <summary>Customers' sign-in, sign-out and account on the storefront (M12), under <c>/api/shop</c>.</summary>
public static class ShopAccountEndpoints
{
    /// <summary>The password was right and the login also needs a code, which was not sent.</summary>
    public const string TwoFactorRequired = "TWO_FACTOR_REQUIRED";

    /// <summary>The password was right and the code or recovery code sent with it was not.</summary>
    public const string InvalidCode = "INVALID_CODE";

    public static RouteGroupBuilder MapShopAccount(this RouteGroupBuilder shop)
    {
        var auth = shop.MapGroup("/auth").AllowAnonymous();
        auth.MapShopRegistration();
        auth.MapShopConfirmation();
        auth.MapShopPasswordReset();

        auth.MapPost("/login", LoginAsync)
            .WithName("ShopLogin")
            .WithValidation<ShopLoginRequest>()
            .RequireRateLimiting(RateLimits.SignIn)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

        auth.MapPost("/logout", LogoutAsync)
            .WithName("ShopLogout");

        shop.MapShopProfile();
        shop.MapShopTwoFactor();

        return shop;
    }

    /// <summary>
    /// Signs a customer login in with the <c>Shop</c> cookie. A wrong password, an unknown email,
    /// a staff user, a locked login and a closed one all get the same 401, the one staff sign-in
    /// gives. Wrong passwords count towards Identity's lockout, as for staff. A login whose email
    /// is not confirmed yet signs in, and the answer says so.
    /// <para>
    /// With two-factor sign-in on (M22), the right password alone answers 401
    /// <c>TWO_FACTOR_REQUIRED</c>, and a wrong code 401 <c>INVALID_CODE</c>, which counts towards the
    /// lockout. Nothing is kept between the two requests.
    /// </para>
    /// </summary>
    private static async Task<Results<Ok<ShopMeResponse>, ProblemHttpResult>> LoginAsync(
        ShopLoginRequest request,
        HttpContext http,
        UserManager<AppUser> users,
        SignInManager<AppUser> signIn,
        AppDbContext db,
        AuditLog audit,
        CancellationToken ct)
    {
        var user = await users.FindByEmailAsync(request.Email);
        if (user is { Kind: UserKind.Customer })
        {
            var result = await signIn.CheckPasswordSignInAsync(user, request.Password, lockoutOnFailure: true);
            if (result.Succeeded && user.TwoFactorEnabled && await SecondFactorAsync(request, user, users, audit, ct) is { } refused)
            {
                return refused;
            }

            if (result.Succeeded)
            {
                await ShopSession.SignInAsync(http, user, signIn.Options);
                await audit.RecordAsync(
                    new AuditDraft(
                        AuditKind.SignedIn, user.Id, "Signed in to the storefront with a password.", ActorUserId: user.Id, Email: request.Email),
                    ct);
                return TypedResults.Ok(await ToMeAsync(user, db, ct));
            }
        }

        await audit.RecordAsync(
            new AuditDraft(AuditKind.SignInFailed, null, "Sign-in to the storefront failed.", Email: request.Email, Anonymous: true), ct);
        return ApiProblem.Create(
            StatusCodes.Status401Unauthorized, AuthEndpoints.InvalidCredentials, "The email or password is not right.");
    }

    /// <summary>Null when the code is right; else the answer that says what is wanted.</summary>
    private static async Task<ProblemHttpResult?> SecondFactorAsync(
        ShopLoginRequest request, AppUser user, UserManager<AppUser> users, AuditLog audit, CancellationToken ct)
    {
        var recovery = !string.IsNullOrWhiteSpace(request.RecoveryCode);
        if (!recovery && string.IsNullOrWhiteSpace(request.Code))
        {
            return ApiProblem.Create(StatusCodes.Status401Unauthorized, TwoFactorRequired, "Enter the code from your authenticator app.");
        }

        var right = recovery
            ? (await users.RedeemTwoFactorRecoveryCodeAsync(user, TwoFactorCodes.NormalizeRecoveryCode(request.RecoveryCode))).Succeeded
            : await users.VerifyTwoFactorTokenAsync(
                user, users.Options.Tokens.AuthenticatorTokenProvider, TwoFactorCodes.NormalizeCode(request.Code));
        if (right)
        {
            await users.ResetAccessFailedCountAsync(user);
            return null;
        }

        await users.AccessFailedAsync(user);
        await audit.RecordAsync(
            new AuditDraft(
                AuditKind.SignInFailed, null,
                recovery ? "Sign-in to the storefront failed: wrong recovery code." : "Sign-in to the storefront failed: wrong code.",
                Email: request.Email, Anonymous: true),
            ct);
        return ApiProblem.Create(StatusCodes.Status401Unauthorized, InvalidCode, "The code is not right.");
    }

    private static async Task<NoContent> LogoutAsync(
        HttpContext http, SignInManager<AppUser> signIn, AuditLog audit, CancellationToken ct)
    {
        if (await ShopSession.UserIdAsync(http, signIn.Options) is { } userId)
        {
            await audit.RecordAsync(
                new AuditDraft(AuditKind.SignedOut, userId, "Signed out of the storefront.", ActorUserId: userId), ct);
        }

        await ShopSession.SignOutAsync(http);
        return TypedResults.NoContent();
    }

    internal static async Task<ShopMeResponse> ToMeAsync(AppUser user, AppDbContext db, CancellationToken ct)
    {
        var customer = user.CustomerId is { } id
            ? await db.Customers().AsNoTracking()
                .Where(c => c.Id == id)
                .Select(c => new { c.Name, c.Phone })
                .SingleOrDefaultAsync(ct)
            : null;
        return new ShopMeResponse(
            user.Email ?? string.Empty,
            user.EmailConfirmed,
            customer?.Name ?? user.DisplayName,
            customer is null ? user.PhoneNumber : customer.Phone,
            user.CustomerId);
    }
}
