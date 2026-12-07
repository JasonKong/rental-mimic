using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Infrastructure.Errors;
using RentalMimic.Api.Infrastructure.Http;
using RentalMimic.Api.Infrastructure.OpenApi;
using RentalMimic.Api.Infrastructure.Security;
using RentalMimic.Api.Modules.Auth;

namespace RentalMimic.Api.Modules.Customers;

/// <summary>
/// A customer's online login (M12) from the back office. Admins and region managers lock it, which
/// ends its sessions, and unlock it, which also opens an account its customer closed on the
/// storefront. Both answer with the customer, and change nothing when there is nothing to change.
/// </summary>
public static class CustomerLoginEndpoints
{
    public static RouteGroupBuilder MapCustomerLogins(this RouteGroupBuilder customers)
    {
        var login = customers.MapGroup("/{id:int}/login").RequireAuthorization(Policies.ManageCustomerLogins);
        login.MapPost("/lock", LockAsync)
            .WithName("LockCustomerLogin")
            .WritesETag()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);
        login.MapPost("/unlock", UnlockAsync)
            .WithName("UnlockCustomerLogin")
            .WritesETag()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);
        return customers;
    }

    /// <summary>
    /// Disables the login without marking it closed, and renews its security stamp, so its
    /// sessions end at their next request and the links already emailed to it stop working.
    /// A login that is locked or closed already stays as it is.
    /// </summary>
    private static async Task<Results<Ok<CustomerResponse>, ProblemHttpResult>> LockAsync(
        int id, AppDbContext db, UserManager<AppUser> users, AuditLog audit, HttpResponse response, CancellationToken ct)
    {
        var customer = await db.Customers().AsNoTracking().SingleOrDefaultAsync(c => c.Id == id, ct);
        if (customer is null)
        {
            return ApiProblem.NotFound("The customer");
        }

        var user = await db.Users.SingleOrDefaultAsync(u => u.CustomerId == id && u.Kind == UserKind.Customer, ct);
        if (user is null)
        {
            return ApiProblem.NotFound("The customer's online login");
        }

        if (user.IsActive)
        {
            Check(await audit.ChangeAsync(
                () =>
                {
                    user.IsActive = false;
                    return users.UpdateSecurityStampAsync(user);
                },
                () => new AuditDraft(AuditKind.CustomerLocked, user.Id, $"Locked the online login of {customer.Code}."),
                ct));
        }

        return await RespondAsync(customer, db, response, ct);
    }

    /// <summary>
    /// Enables a locked or closed login, clears its closing and any lockout from wrong passwords,
    /// and renews its security stamp. An active login stays as it is.
    /// </summary>
    private static async Task<Results<Ok<CustomerResponse>, ProblemHttpResult>> UnlockAsync(
        int id, AppDbContext db, UserManager<AppUser> users, AuditLog audit, HttpResponse response, CancellationToken ct)
    {
        var customer = await db.Customers().AsNoTracking().SingleOrDefaultAsync(c => c.Id == id, ct);
        if (customer is null)
        {
            return ApiProblem.NotFound("The customer");
        }

        var user = await db.Users.SingleOrDefaultAsync(u => u.CustomerId == id && u.Kind == UserKind.Customer, ct);
        if (user is null)
        {
            return ApiProblem.NotFound("The customer's online login");
        }

        if (!user.IsActive || user.ClosedAt is not null)
        {
            var details = user.ClosedAt is null
                ? $"Unlocked the online login of {customer.Code}."
                : $"Opened the closed online login of {customer.Code} again.";
            Check(await audit.ChangeAsync(
                () =>
                {
                    user.IsActive = true;
                    user.ClosedAt = null;
                    user.LockoutEnd = null;
                    user.AccessFailedCount = 0;
                    return users.UpdateSecurityStampAsync(user);
                },
                () => new AuditDraft(AuditKind.CustomerUnlocked, user.Id, details),
                ct));
        }

        return await RespondAsync(customer, db, response, ct);
    }

    private static async Task<Ok<CustomerResponse>> RespondAsync(
        Customer customer, AppDbContext db, HttpResponse response, CancellationToken ct)
    {
        ETags.Write(response, customer.RowVersion);
        return TypedResults.Ok(await CustomerEndpoints.ToResponseAsync(customer, db, ct));
    }

    private static void Check(IdentityResult result)
    {
        if (!result.Succeeded)
        {
            throw new InvalidOperationException(string.Join(" ", result.Errors.Select(e => e.Description)));
        }
    }
}
