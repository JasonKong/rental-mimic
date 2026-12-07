using System.Globalization;
using FluentValidation;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Infrastructure.Errors;
using RentalMimic.Api.Infrastructure.Security;
using RentalMimic.Api.Infrastructure.Validation;
using RentalMimic.Api.Modules.Auth;

namespace RentalMimic.Api.Modules.Shop;

public sealed record ShopForgotRequest(string Email);

public sealed class ShopForgotRequestValidator : AbstractValidator<ShopForgotRequest>
{
    public ShopForgotRequestValidator()
    {
        RuleFor(r => r.Email).NotEmpty().WithMessage("Enter your email address.")
            .EmailAddress().WithMessage("Enter an email address such as name@example.com.");
    }
}

/// <summary>The login's id and the token from the reset email's link, and the new password.</summary>
public sealed record ShopResetRequest(int Id, string Token, string Password);

public sealed class ShopResetRequestValidator : AbstractValidator<ShopResetRequest>
{
    public ShopResetRequestValidator()
    {
        RuleFor(r => r.Id).GreaterThan(0).WithMessage("The link is not complete.");
        RuleFor(r => r.Token).NotEmpty().WithMessage("The link is not complete.");
        RuleFor(r => r.Password).NotEmpty().WithMessage("Choose a password.");
    }
}

/// <summary>A forgotten password (M12): a link by email that lasts 1 hour and works once.</summary>
public static class ShopPasswordReset
{
    public static RouteGroupBuilder MapShopPasswordReset(this RouteGroupBuilder auth)
    {
        auth.MapPost("/forgot", ForgotAsync)
            .WithName("ShopForgotPassword")
            .WithValidation<ShopForgotRequest>()
            .RequireRateLimiting(RateLimits.SignIn)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

        auth.MapPost("/reset", ResetAsync)
            .WithName("ShopResetPassword")
            .WithValidation<ShopResetRequest>()
            .RequireRateLimiting(RateLimits.SignIn)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
        return auth;
    }

    /// <summary>
    /// Sends a reset link to an active customer login, confirmed or not, and nothing to any other
    /// address; the answer is the same 202 either way.
    /// </summary>
    private static async Task<Accepted> ForgotAsync(
        ShopForgotRequest request, UserManager<AppUser> users, AppDbContext db, ShopEmails emails, CancellationToken ct)
    {
        var user = await users.FindByEmailAsync(request.Email.Trim());
        if (user is { Kind: UserKind.Customer, IsActive: true })
        {
            emails.QueueResetPassword(user, await users.GeneratePasswordResetTokenAsync(user));
            await db.SaveChangesAsync(ct);
        }

        return TypedResults.Accepted((string?)null);
    }

    /// <summary>
    /// Sets the new password if the link is good: a new security stamp comes with it, so the link
    /// works once and every session of the login ends. A lockout from wrong passwords ends too.
    /// It does not sign in. A bad link is a 400 <c>TOKEN_INVALID</c>; a good link with a password
    /// that breaks the rules is a field error, and the link still works.
    /// </summary>
    private static async Task<Results<NoContent, ProblemHttpResult, ValidationProblem>> ResetAsync(
        ShopResetRequest request, UserManager<AppUser> users, AuditLog audit, CancellationToken ct)
    {
        var user = await users.FindByIdAsync(request.Id.ToString(CultureInfo.InvariantCulture));
        if (user is not { Kind: UserKind.Customer, IsActive: true })
        {
            return Invalid();
        }

        var result = await audit.ChangeAsync(
            async () =>
            {
                var reset = await users.ResetPasswordAsync(user, request.Token, request.Password);
                if (!reset.Succeeded)
                {
                    return reset;
                }

                user.LockoutEnd = null;
                user.AccessFailedCount = 0;
                return await users.UpdateAsync(user);
            },
            () => new AuditDraft(
                AuditKind.CustomerPasswordReset, user.Id, "Set a new password on the storefront from a reset link.", ActorUserId: user.Id, Email: user.Email),
            ct);
        if (result.Succeeded)
        {
            return TypedResults.NoContent();
        }

        var passwordErrors = result.Errors.Where(e => e.Code.StartsWith("Password", StringComparison.Ordinal)).Select(e => e.Description).Distinct().ToArray();
        return passwordErrors.Length > 0
            ? ApiProblem.Validation(new Dictionary<string, string[]> { ["password"] = passwordErrors })
            : Invalid();
    }

    private static ProblemHttpResult Invalid() => ApiProblem.Create(
        StatusCodes.Status400BadRequest, ShopConfirmation.TokenInvalid, "This link has expired or has already been used. Ask for a new one.");
}
