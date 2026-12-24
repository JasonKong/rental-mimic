using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using RentalMimic.Api.Infrastructure.Errors;
using RentalMimic.Api.Infrastructure.Security;
using RentalMimic.Api.Infrastructure.Validation;
using RentalMimic.Api.Modules.Auth;

namespace RentalMimic.Api.Modules.Shop;

/// <summary>
/// A customer's two-factor sign-in (M22), as staff have since M10, under
/// <c>/api/shop/me/two-factor</c>. Each change that renews the security stamp signs this browser in
/// again, which ends the customer's other sessions.
/// </summary>
public static class ShopTwoFactor
{
    public static RouteGroupBuilder MapShopTwoFactor(this RouteGroupBuilder shop)
    {
        var twoFactor = shop.MapGroup("/me/two-factor").RequireAuthorization(ShopSession.Policy);
        twoFactor.MapGet("", StatusAsync).WithName("GetShopTwoFactor");
        twoFactor.MapPost("/key", NewKeyAsync)
            .WithName("NewShopAuthenticatorKey")
            .ProducesProblem(StatusCodes.Status409Conflict);
        twoFactor.MapPost("", EnableAsync)
            .WithName("EnableShopTwoFactor")
            .WithValidation<TwoFactorCodeRequest>()
            .ProducesProblem(StatusCodes.Status409Conflict);
        twoFactor.MapDelete("", DisableAsync)
            .WithName("DisableShopTwoFactor")
            .WithValidation<TwoFactorCodeRequest>()
            .ProducesProblem(StatusCodes.Status409Conflict);
        twoFactor.MapPost("/recovery-codes", RenewRecoveryCodesAsync)
            .WithName("RenewShopRecoveryCodes")
            .ProducesProblem(StatusCodes.Status409Conflict);
        return shop;
    }

    private static async Task<Results<Ok<TwoFactorStatus>, ProblemHttpResult>> StatusAsync(HttpContext http, UserManager<AppUser> users)
    {
        http.Response.Headers.CacheControl = "no-store";
        var user = await users.GetUserAsync(http.User);
        return user is null
            ? NotSignedIn()
            : TypedResults.Ok(new TwoFactorStatus(user.TwoFactorEnabled, await users.CountRecoveryCodesAsync(user)));
    }

    private static async Task<Results<Ok<AuthenticatorKeyResponse>, ProblemHttpResult>> NewKeyAsync(
        HttpContext http, UserManager<AppUser> users, SignInManager<AppUser> signIn)
    {
        http.Response.Headers.CacheControl = "no-store";
        var user = await users.GetUserAsync(http.User);
        if (user is null)
        {
            return NotSignedIn();
        }

        if (user.TwoFactorEnabled)
        {
            return ApiProblem.Conflict(TwoFactorEndpoints.TwoFactorOn, "Two-factor sign-in is already on.", "Turn it off before getting a new key.");
        }

        Check(await users.ResetAuthenticatorKeyAsync(user));
        await ShopSession.SignInAsync(http, user, signIn.Options);
        var key = await users.GetAuthenticatorKeyAsync(user) ?? string.Empty;
        return TypedResults.Ok(new AuthenticatorKeyResponse(
            TwoFactorCodes.FormatKey(key), TwoFactorCodes.AuthenticatorUri(user.Email ?? string.Empty, key)));
    }

    private static async Task<Results<Ok<RecoveryCodesResponse>, ProblemHttpResult, ValidationProblem>> EnableAsync(
        TwoFactorCodeRequest request, HttpContext http, UserManager<AppUser> users, SignInManager<AppUser> signIn, AuditLog audit, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        var user = await users.GetUserAsync(http.User);
        if (user is null)
        {
            return NotSignedIn();
        }

        if (user.TwoFactorEnabled)
        {
            return ApiProblem.Conflict(TwoFactorEndpoints.TwoFactorOn, "Two-factor sign-in is already on.");
        }

        if (await users.GetAuthenticatorKeyAsync(user) is null)
        {
            return ApiProblem.Conflict(TwoFactorEndpoints.TwoFactorOff, "There is no key yet.", "Get a new key and add it to your authenticator app first.");
        }

        if (!await VerifyAsync(users, user, request.Code))
        {
            return ApiProblem.Validation("code", "The code is not right. Check the app shows this account's code.");
        }

        IEnumerable<string> codes = [];
        Check(await audit.ChangeAsync(
            async () =>
            {
                Check(await users.SetTwoFactorEnabledAsync(user, true));
                codes = await users.GenerateNewTwoFactorRecoveryCodesAsync(user, TwoFactorCodes.RecoveryCodeCount) ?? [];
                return IdentityResult.Success;
            },
            () => new AuditDraft(AuditKind.TwoFactorEnabled, user.Id, TwoFactorEndpoints.TurnedOn, ActorUserId: user.Id),
            ct));
        await ShopSession.SignInAsync(http, user, signIn.Options);
        return TypedResults.Ok(new RecoveryCodesResponse([.. codes]));
    }

    private static async Task<Results<NoContent, ProblemHttpResult, ValidationProblem>> DisableAsync(
        [FromBody] TwoFactorCodeRequest request, HttpContext http, UserManager<AppUser> users, SignInManager<AppUser> signIn, AuditLog audit, CancellationToken ct)
    {
        var user = await users.GetUserAsync(http.User);
        if (user is null)
        {
            return NotSignedIn();
        }

        if (!user.TwoFactorEnabled)
        {
            return ApiProblem.Conflict(TwoFactorEndpoints.TwoFactorOff, "Two-factor sign-in is already off.");
        }

        if (!await VerifyAsync(users, user, request.Code))
        {
            return ApiProblem.Validation("code", "The code is not right.");
        }

        Check(await audit.ChangeAsync(
            async () =>
            {
                await TwoFactorEndpoints.TurnOffAsync(users, user);
                return IdentityResult.Success;
            },
            () => new AuditDraft(AuditKind.TwoFactorDisabled, user.Id, "Turned off two-factor sign-in.", ActorUserId: user.Id),
            ct));
        await ShopSession.SignInAsync(http, user, signIn.Options);
        return TypedResults.NoContent();
    }

    private static async Task<Results<Ok<RecoveryCodesResponse>, ProblemHttpResult>> RenewRecoveryCodesAsync(
        HttpContext http, UserManager<AppUser> users, AuditLog audit, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        var user = await users.GetUserAsync(http.User);
        if (user is null)
        {
            return NotSignedIn();
        }

        if (!user.TwoFactorEnabled)
        {
            return ApiProblem.Conflict(TwoFactorEndpoints.TwoFactorOff, "Two-factor sign-in is off.", "Turn it on to get recovery codes.");
        }

        IEnumerable<string> codes = [];
        Check(await audit.ChangeAsync(
            async () =>
            {
                codes = await users.GenerateNewTwoFactorRecoveryCodesAsync(user, TwoFactorCodes.RecoveryCodeCount) ?? [];
                return IdentityResult.Success;
            },
            () => new AuditDraft(AuditKind.RecoveryCodesRenewed, user.Id, "Got new recovery codes.", ActorUserId: user.Id),
            ct));
        return TypedResults.Ok(new RecoveryCodesResponse([.. codes]));
    }

    private static Task<bool> VerifyAsync(UserManager<AppUser> users, AppUser user, string code) =>
        users.VerifyTwoFactorTokenAsync(user, users.Options.Tokens.AuthenticatorTokenProvider, TwoFactorCodes.NormalizeCode(code));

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
