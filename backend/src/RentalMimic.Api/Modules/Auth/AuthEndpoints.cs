using FluentValidation;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using RentalMimic.Api.Infrastructure.Errors;
using RentalMimic.Api.Infrastructure.Security;
using RentalMimic.Api.Infrastructure.Validation;

namespace RentalMimic.Api.Modules.Auth;

public sealed record LoginRequest(string Email, string Password);

public sealed record MeResponse(
    int Id, string Email, string DisplayName, UserRole Role, int? HomeBranchId, int? RegionId);

/// <summary>
/// The password step's answer: the signed-in user, or, for an account with two-factor sign-in,
/// <c>twoFactorRequired</c> and no user until the second step.
/// </summary>
public sealed record LoginResponse(bool TwoFactorRequired, MeResponse? User);

/// <summary>The second step of a two-factor sign-in: a code from the authenticator app, or a recovery code.</summary>
public sealed record TwoFactorLoginRequest(string? Code = null, string? RecoveryCode = null);

public sealed class TwoFactorLoginRequestValidator : AbstractValidator<TwoFactorLoginRequest>
{
    public TwoFactorLoginRequestValidator()
    {
        RuleFor(r => r.Code).NotEmpty().WithMessage("Enter the code from your authenticator app.")
            .When(r => string.IsNullOrWhiteSpace(r.RecoveryCode));
        RuleFor(r => r.RecoveryCode).Empty().WithMessage("Send a code or a recovery code, not both.")
            .When(r => !string.IsNullOrWhiteSpace(r.Code));
    }
}

/// <summary>The signed-in user's current password and the new one.</summary>
public sealed record ChangePasswordRequest(string CurrentPassword, string NewPassword);

public sealed class ChangePasswordRequestValidator : AbstractValidator<ChangePasswordRequest>
{
    public ChangePasswordRequestValidator()
    {
        RuleFor(r => r.CurrentPassword).NotEmpty().WithMessage("Enter your current password.");
        RuleFor(r => r.NewPassword).NotEmpty().WithMessage("Enter a new password.");
    }
}

public sealed class LoginRequestValidator : AbstractValidator<LoginRequest>
{
    public LoginRequestValidator()
    {
        RuleFor(r => r.Email).NotEmpty().WithMessage("Enter your email address.")
            .EmailAddress().WithMessage("Enter a valid email address.");
        RuleFor(r => r.Password).NotEmpty().WithMessage("Enter your password.");
    }
}

public static class AuthEndpoints
{
    public const string InvalidCredentials = "INVALID_CREDENTIALS";

    /// <summary>The second step of a two-factor sign-in came without its cookie, or after it expired.</summary>
    public const string SignInAgain = "SIGN_IN_AGAIN";

    public static RouteGroupBuilder MapAuth(this RouteGroupBuilder api)
    {
        var auth = api.MapGroup("/auth").WithTags("Auth");

        auth.MapPost("/login", LoginAsync)
            .WithName("Login")
            .AllowAnonymous()
            .WithValidation<LoginRequest>()
            .RequireRateLimiting(RateLimits.SignIn)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

        auth.MapPost("/login/two-factor", TwoFactorLoginAsync)
            .WithName("LoginTwoFactor")
            .AllowAnonymous()
            .WithValidation<TwoFactorLoginRequest>()
            .RequireRateLimiting(RateLimits.SignIn)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

        auth.MapPost("/logout", LogoutAsync)
            .WithName("Logout")
            .AllowAnonymous();

        auth.MapGet("/me", MeAsync)
            .WithName("GetMe");

        auth.MapPut("/password", ChangePasswordAsync)
            .WithName("ChangePassword")
            .WithValidation<ChangePasswordRequest>()
            .RequireRateLimiting(RateLimits.SignIn)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

        auth.MapTwoFactor();
        api.MapUsers();
        api.MapAudit();
        return api;
    }

    /// <summary>
    /// Signs in with a session cookie. A wrong email, a wrong password, a disabled account, a
    /// locked one and a customer's login (M12) all get the same 401, so the answer does not reveal
    /// which accounts exist. For an
    /// account with two-factor sign-in, the answer is <c>twoFactorRequired</c> and a short-lived
    /// cookie for the second step, without signing in.
    /// </summary>
    private static async Task<Results<Ok<LoginResponse>, ProblemHttpResult>> LoginAsync(
        LoginRequest request, UserManager<AppUser> users, SignInManager<AppUser> signIn, AuditLog audit, CancellationToken ct)
    {
        var user = await users.FindByEmailAsync(request.Email);
        if (user is { Kind: UserKind.Staff })
        {
            var result = await signIn.PasswordSignInAsync(user, request.Password, isPersistent: false, lockoutOnFailure: true);
            if (result.Succeeded)
            {
                await audit.RecordAsync(SignedIn(user, request.Email, "with a password"), ct);
                return TypedResults.Ok(new LoginResponse(false, await ToMeAsync(user, users)));
            }

            // The sign-in is recorded once the second step succeeds or fails.
            if (result.RequiresTwoFactor)
            {
                return TypedResults.Ok(new LoginResponse(true, null));
            }
        }

        // The entry says no more than the answer does: not whether the email is a user's.
        await audit.RecordAsync(
            new AuditDraft(AuditKind.SignInFailed, null, "Sign-in failed.", Email: request.Email, Anonymous: true), ct);
        return ApiProblem.Create(
            StatusCodes.Status401Unauthorized, InvalidCredentials, "The email or password is not right.");
    }

    /// <summary>
    /// The second step: a code from the authenticator app, or a recovery code, which works once.
    /// Wrong codes of either kind count towards the same lockout as wrong passwords, and a locked
    /// account gets the same 401 as a wrong code.
    /// </summary>
    private static async Task<Results<Ok<MeResponse>, ProblemHttpResult>> TwoFactorLoginAsync(
        TwoFactorLoginRequest request, UserManager<AppUser> users, SignInManager<AppUser> signIn, AuditLog audit, CancellationToken ct)
    {
        var user = await signIn.GetTwoFactorAuthenticationUserAsync();
        if (user is null)
        {
            return ApiProblem.Create(
                StatusCodes.Status401Unauthorized, SignInAgain, "Sign in with your password again.");
        }

        SignInResult result;
        if (!string.IsNullOrWhiteSpace(request.RecoveryCode))
        {
            // Identity checks neither the lockout nor a disabled account before a recovery code,
            // and does not count a wrong one.
            if (await users.IsLockedOutAsync(user) || !await signIn.CanSignInAsync(user))
            {
                result = SignInResult.Failed;
            }
            else
            {
                result = await signIn.TwoFactorRecoveryCodeSignInAsync(TwoFactorCodes.NormalizeRecoveryCode(request.RecoveryCode));
                if (!result.Succeeded)
                {
                    await users.AccessFailedAsync(user);
                }
            }
        }
        else
        {
            result = await signIn.TwoFactorAuthenticatorSignInAsync(
                TwoFactorCodes.NormalizeCode(request.Code), isPersistent: false, rememberClient: false);
        }

        var recovery = !string.IsNullOrWhiteSpace(request.RecoveryCode);
        if (!result.Succeeded)
        {
            await audit.RecordAsync(
                new AuditDraft(
                    AuditKind.SignInFailed,
                    null,
                    recovery ? "Sign-in failed at the recovery code." : "Sign-in failed at the code from the app.",
                    Email: user.Email,
                    Anonymous: true),
                ct);
            return ApiProblem.Create(StatusCodes.Status401Unauthorized, InvalidCredentials, "The code is not right.");
        }

        await audit.RecordAsync(
            SignedIn(user, user.Email, recovery ? "with a password and a recovery code" : "with a password and a code from the app"), ct);
        return TypedResults.Ok(await ToMeAsync(user, users));
    }

    private static async Task<NoContent> LogoutAsync(
        HttpContext http, SignInManager<AppUser> signIn, AuditLog audit, CancellationToken ct)
    {
        if (UserScope.From(http.User) is { } scope)
        {
            await audit.RecordAsync(new AuditDraft(AuditKind.SignedOut, scope.UserId, "Signed out.", ActorUserId: scope.UserId), ct);
        }

        await signIn.SignOutAsync();
        return TypedResults.NoContent();
    }

    private static AuditDraft SignedIn(AppUser user, string? email, string how) =>
        new(AuditKind.SignedIn, user.Id, $"Signed in {how}.", ActorUserId: user.Id, Email: email);

    private static async Task<Results<Ok<MeResponse>, ProblemHttpResult>> MeAsync(
        HttpContext http, UserManager<AppUser> users)
    {
        var user = await users.GetUserAsync(http.User);
        return user is null
            ? ApiProblem.Create(StatusCodes.Status401Unauthorized, ErrorCodes.Unauthenticated, "You are not signed in.")
            : TypedResults.Ok(await ToMeAsync(user, users));
    }

    /// <summary>
    /// Changes the signed-in user's password. The user's other sessions end at their next request;
    /// this one is signed in again with the new security stamp.
    /// </summary>
    private static async Task<Results<NoContent, ProblemHttpResult, ValidationProblem>> ChangePasswordAsync(
        ChangePasswordRequest request, HttpContext http, UserManager<AppUser> users, SignInManager<AppUser> signIn, AuditLog audit, CancellationToken ct)
    {
        var user = await users.GetUserAsync(http.User);
        if (user is null)
        {
            return ApiProblem.Create(StatusCodes.Status401Unauthorized, ErrorCodes.Unauthenticated, "You are not signed in.");
        }

        var result = await audit.ChangeAsync(
            () => users.ChangePasswordAsync(user, request.CurrentPassword, request.NewPassword),
            () => new AuditDraft(AuditKind.PasswordChanged, user.Id, "Changed their own password."),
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

        await signIn.RefreshSignInAsync(user);
        return TypedResults.NoContent();
    }

    private static async Task<MeResponse> ToMeAsync(AppUser user, UserManager<AppUser> users)
    {
        var roles = await users.GetRolesAsync(user);
        var role = Enum.Parse<UserRole>(roles.Single());
        return new MeResponse(user.Id, user.Email ?? string.Empty, user.DisplayName, role, user.HomeBranchId, user.RegionId);
    }
}
