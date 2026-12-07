using FluentValidation;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Infrastructure.Errors;
using RentalMimic.Api.Infrastructure.Security;
using RentalMimic.Api.Infrastructure.Validation;
using RentalMimic.Api.Modules.Auth;

namespace RentalMimic.Api.Modules.Shop;

public sealed record ShopRegisterRequest(string Name, string Email, string? Phone, string Password);

/// <summary>The customer's own fields with the back office's rules for a customer (M5).</summary>
public sealed class ShopRegisterRequestValidator : AbstractValidator<ShopRegisterRequest>
{
    public ShopRegisterRequestValidator()
    {
        RuleFor(r => r.Name).Must(name => !string.IsNullOrWhiteSpace(name)).WithMessage("Enter your name.");
        RuleFor(r => r.Name.Trim()).MaximumLength(100).WithMessage("Use at most 100 characters.")
            .OverridePropertyName(nameof(ShopRegisterRequest.Name))
            .When(r => r.Name is not null);
        RuleFor(r => r.Email).Must(email => !string.IsNullOrWhiteSpace(email)).WithMessage("Enter your email address.");
        RuleFor(r => r.Email.Trim()).MaximumLength(254).WithMessage("Use at most 254 characters.")
            .EmailAddress().WithMessage("Enter an email address such as name@example.com.")
            .OverridePropertyName(nameof(ShopRegisterRequest.Email))
            .When(r => !string.IsNullOrWhiteSpace(r.Email));
        RuleFor(r => r.Phone!.Trim()).MaximumLength(30).WithMessage("Use at most 30 characters.")
            .Matches(@"^[0-9 +()\-]*\z").WithMessage("Use digits, spaces and + ( ) - only.")
            .OverridePropertyName(nameof(ShopRegisterRequest.Phone))
            .When(r => !string.IsNullOrWhiteSpace(r.Phone));
        RuleFor(r => r.Password).NotEmpty().WithMessage("Choose a password.");
    }
}

/// <summary>
/// Opening an account on the storefront (M12). Every registration that passes the field rules
/// gets the same 202, so the answer never says whether the address has an account; what happens
/// next arrives by email, to the address's owner. Registering never signs in.
/// </summary>
public static class ShopRegistration
{
    public static RouteGroupBuilder MapShopRegistration(this RouteGroupBuilder auth)
    {
        auth.MapPost("/register", RegisterAsync)
            .WithName("ShopRegister")
            .WithValidation<ShopRegisterRequest>()
            .RequireRateLimiting(RateLimits.SignIn)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
        return auth;
    }

    /// <summary>
    /// The password rules come first, for every address alike. Then:
    /// a new address gets a login and a confirmation email; a closed or locked customer login's
    /// address gets an email saying a branch can open it again; an address whose customer login is
    /// not confirmed yet gets the confirmation email again, and keeps its name and password; a
    /// confirmed customer's address gets an email saying the account exists; a staff user's
    /// address gets one saying it cannot be used for the storefront. The password is hashed in
    /// every case, so the time taken does not tell them apart either.
    /// </summary>
    private static async Task<Results<Accepted, ValidationProblem>> RegisterAsync(
        ShopRegisterRequest request,
        UserManager<AppUser> users,
        AppDbContext db,
        ShopEmails emails,
        AuditLog audit,
        CancellationToken ct)
    {
        var email = request.Email.Trim();
        var phone = string.IsNullOrWhiteSpace(request.Phone) ? null : request.Phone.Trim();
        var login = new AppUser
        {
            Kind = UserKind.Customer,
            UserName = email,
            Email = email,
            DisplayName = request.Name.Trim(),
            PhoneNumber = phone,
        };
        if (await PasswordErrorsAsync(users, login, request.Password) is { } passwordErrors)
        {
            return passwordErrors;
        }

        var existing = await users.FindByEmailAsync(email);
        if (existing is null)
        {
            var result = await audit.ChangeAsync(
                async () =>
                {
                    var created = await users.CreateAsync(login, request.Password);
                    if (created.Succeeded)
                    {
                        // Written by the audit entry's save, in the same transaction.
                        emails.QueueConfirmEmail(login, await users.GenerateEmailConfirmationTokenAsync(login));
                    }

                    return created;
                },
                () => new AuditDraft(
                    AuditKind.CustomerRegistered, login.Id, "Opened an account on the storefront.", ActorUserId: login.Id, Email: email),
                ct);
            if (result.Succeeded || result.Errors.Any(e => e.Code is nameof(IdentityErrorDescriber.DuplicateEmail)))
            {
                // A duplicate here is a registration for the same address at the same moment, which has the email in hand.
                return TypedResults.Accepted((string?)null);
            }

            return ApiProblem.Validation("email", "Enter an email address such as name@example.com.");
        }

        // The same work as a new login, so the time does not say the address is in use.
        _ = users.PasswordHasher.HashPassword(login, request.Password);
        switch (existing)
        {
            case { Kind: UserKind.Customer, IsActive: false }:
                emails.QueueAccountClosed(existing.Email!);
                await db.SaveChangesAsync(ct);
                break;
            case { Kind: UserKind.Customer, EmailConfirmed: false }:
                emails.QueueConfirmEmail(existing, await users.GenerateEmailConfirmationTokenAsync(existing));
                await audit.RecordAsync(
                    new AuditDraft(
                        AuditKind.CustomerRegistered,
                        existing.Id,
                        "Registered again before confirming the email; the confirmation email was sent again.",
                        Email: email,
                        Anonymous: true),
                    ct);
                break;
            case { Kind: UserKind.Customer }:
                emails.QueueAccountExists(existing.Email!);
                await db.SaveChangesAsync(ct);
                break;
            default:
                emails.QueueStaffAddress(existing.Email!);
                await db.SaveChangesAsync(ct);
                break;
        }

        return TypedResults.Accepted((string?)null);
    }

    /// <summary>The staff password rules (M1), as field errors on <c>password</c>.</summary>
    private static async Task<ValidationProblem?> PasswordErrorsAsync(UserManager<AppUser> users, AppUser user, string password)
    {
        var messages = new List<string>();
        foreach (var validator in users.PasswordValidators)
        {
            var result = await validator.ValidateAsync(users, user, password);
            messages.AddRange(result.Errors.Select(e => e.Description).Where(m => !messages.Contains(m)));
        }

        return messages.Count == 0
            ? null
            : ApiProblem.Validation(new Dictionary<string, string[]> { ["password"] = [.. messages] });
    }
}
