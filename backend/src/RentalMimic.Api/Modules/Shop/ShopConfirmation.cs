using System.Globalization;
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

/// <summary>The login's id and the token, both from the confirmation email's link.</summary>
public sealed record ShopConfirmRequest(int Id, string Token);

public sealed class ShopConfirmRequestValidator : AbstractValidator<ShopConfirmRequest>
{
    public ShopConfirmRequestValidator()
    {
        RuleFor(r => r.Id).GreaterThan(0).WithMessage("The link is not complete.");
        RuleFor(r => r.Token).NotEmpty().WithMessage("The link is not complete.");
    }
}

public sealed record ShopResendRequest(string Email);

public sealed class ShopResendRequestValidator : AbstractValidator<ShopResendRequest>
{
    public ShopResendRequestValidator()
    {
        RuleFor(r => r.Email).NotEmpty().WithMessage("Enter your email address.")
            .EmailAddress().WithMessage("Enter an email address such as name@example.com.");
    }
}

/// <summary>
/// Confirming a customer login's email from the link in its email (M12). Only then does the login
/// get a customer: the one staff made for this address, or a new one.
/// </summary>
public static class ShopConfirmation
{
    /// <summary>A confirmation or reset link that is expired, used, for another login or made up.</summary>
    public const string TokenInvalid = "TOKEN_INVALID";

    public static RouteGroupBuilder MapShopConfirmation(this RouteGroupBuilder auth)
    {
        auth.MapPost("/confirm", ConfirmAsync)
            .WithName("ShopConfirmEmail")
            .WithValidation<ShopConfirmRequest>()
            .RequireRateLimiting(RateLimits.SignIn)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);

        auth.MapPost("/confirm/resend", ResendAsync)
            .WithName("ShopResendConfirmation")
            .WithValidation<ShopResendRequest>()
            .RequireRateLimiting(RateLimits.SignIn)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
        return auth;
    }

    /// <summary>
    /// Confirms the address, binds or makes the customer and renews the security stamp, so the
    /// link works once, in one transaction with its audit entry; then signs in. A link that is
    /// expired, used, wrong or for a login that is not a customer's is a 400 <c>TOKEN_INVALID</c>.
    /// </summary>
    private static async Task<Results<Ok<ShopMeResponse>, ProblemHttpResult, ValidationProblem>> ConfirmAsync(
        ShopConfirmRequest request,
        HttpContext http,
        UserManager<AppUser> users,
        SignInManager<AppUser> signIn,
        AppDbContext db,
        AuditLog audit,
        CancellationToken ct)
    {
        var user = await users.FindByIdAsync(request.Id.ToString(CultureInfo.InvariantCulture));
        if (user is not { Kind: UserKind.Customer, IsActive: true, EmailConfirmed: false })
        {
            return Invalid();
        }

        string? bound = null;
        var result = await audit.ChangeAsync(
            async () =>
            {
                var confirmed = await users.ConfirmEmailAsync(user, request.Token);
                if (!confirmed.Succeeded)
                {
                    return confirmed;
                }

                var customer = await StaffCustomerAsync(db, user.Email!, ct);
                bound = customer is null ? null : $"bound to {customer.Code} {customer.Name}, which staff made";
                if (customer is null)
                {
                    customer = new Customer
                    {
                        Name = user.DisplayName,
                        Type = CustomerType.Account,
                        Email = user.Email,
                        Phone = user.PhoneNumber,
                        DiscountPercent = 0,
                    };
                    db.Customers().Add(customer);
                    await db.SaveChangesAsync(ct);
                    bound = $"made the new customer {customer.Code}";
                }

                user.CustomerId = customer.Id;
                return await users.UpdateSecurityStampAsync(user);
            },
            () => new AuditDraft(
                AuditKind.CustomerEmailConfirmed, user.Id, $"Confirmed the email on the storefront; {bound}.", ActorUserId: user.Id, Email: user.Email),
            ct);
        if (!result.Succeeded)
        {
            return Invalid();
        }

        await ShopSession.SignInAsync(http, user, signIn.Options);
        return TypedResults.Ok(await ShopAccountEndpoints.ToMeAsync(user, db, ct));
    }

    /// <summary>
    /// Sends the confirmation email again to a customer login that is not confirmed yet, and
    /// nothing to any other address; the answer is the same 202 either way.
    /// </summary>
    private static async Task<Accepted> ResendAsync(
        ShopResendRequest request, UserManager<AppUser> users, AppDbContext db, ShopEmails emails, CancellationToken ct)
    {
        var user = await users.FindByEmailAsync(request.Email.Trim());
        if (user is { Kind: UserKind.Customer, IsActive: true, EmailConfirmed: false })
        {
            emails.QueueConfirmEmail(user, await users.GenerateEmailConfirmationTokenAsync(user));
            await db.SaveChangesAsync(ct);
        }

        return TypedResults.Accepted((string?)null);
    }

    /// <summary>
    /// The active account customer with this email that has no login yet, which staff made: the
    /// oldest, if there are several. Its discount comes with it.
    /// </summary>
    private static Task<Customer?> StaffCustomerAsync(AppDbContext db, string email, CancellationToken ct) =>
        db.Customers()
            .Where(c => c.Type == CustomerType.Account && c.IsActive && c.Email == email)
            .Where(c => !db.Users.Any(u => u.CustomerId == c.Id))
            .OrderBy(c => c.Id)
            .FirstOrDefaultAsync(ct);

    private static ProblemHttpResult Invalid() => ApiProblem.Create(
        StatusCodes.Status400BadRequest, TokenInvalid, "This link has expired or has already been used. Ask for a new one.");
}
