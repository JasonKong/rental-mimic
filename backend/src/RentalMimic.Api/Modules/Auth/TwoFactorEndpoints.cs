using System.Globalization;
using System.Text;
using FluentValidation;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using RentalMimic.Api.Infrastructure.Errors;
using RentalMimic.Api.Infrastructure.Security;
using RentalMimic.Api.Infrastructure.Validation;

namespace RentalMimic.Api.Modules.Auth;

/// <summary>Whether the signed-in user has two-factor sign-in, and how many unused recovery codes they have.</summary>
public sealed record TwoFactorStatus(bool Enabled, int RecoveryCodesLeft);

/// <summary>
/// A new authenticator key: as text, in groups of four, for typing into the app, and as an
/// <c>otpauth://</c> URI for its QR code.
/// </summary>
public sealed record AuthenticatorKeyResponse(string SharedKey, string AuthenticatorUri);

/// <summary>Ten new recovery codes. They are shown this once; each works once.</summary>
public sealed record RecoveryCodesResponse(IReadOnlyList<string> RecoveryCodes);

/// <summary>A code from the authenticator app.</summary>
public sealed record TwoFactorCodeRequest(string Code);

public sealed class TwoFactorCodeRequestValidator : AbstractValidator<TwoFactorCodeRequest>
{
    public TwoFactorCodeRequestValidator() =>
        RuleFor(r => r.Code).NotEmpty().WithMessage("Enter the code from your authenticator app.");
}

/// <summary>How the API reads codes as people type them.</summary>
public static class TwoFactorCodes
{
    public const int RecoveryCodeCount = 10;

    /// <summary>Six digits; spaces and hyphens, which some apps show, are ignored.</summary>
    public static string NormalizeCode(string? code) =>
        (code ?? string.Empty).Replace(" ", string.Empty, StringComparison.Ordinal).Replace("-", string.Empty, StringComparison.Ordinal);

    /// <summary>Recovery codes are capitals and digits, such as <c>4X7KB-MQ2TR</c>; case does not matter.</summary>
    public static string NormalizeRecoveryCode(string? code) =>
        (code ?? string.Empty).Trim().ToUpperInvariant();

    /// <summary>The key in groups of four lower-case characters, as authenticator apps accept it.</summary>
    public static string FormatKey(string key)
    {
        var text = new StringBuilder();
        for (var i = 0; i < key.Length; i += 4)
        {
            if (i > 0)
            {
                text.Append(' ');
            }

            text.Append(key.AsSpan(i, Math.Min(4, key.Length - i)));
        }

        return text.ToString().ToLowerInvariant();
    }

    /// <summary>The key's <c>otpauth://</c> URI (Google's Key Uri Format), with the app's name as the issuer.</summary>
    public static string AuthenticatorUri(string email, string key) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"otpauth://totp/{Uri.EscapeDataString("rental-mimic")}:{Uri.EscapeDataString(email)}?secret={key}&issuer={Uri.EscapeDataString("rental-mimic")}&digits=6");
}

/// <summary>
/// The signed-in user's two-factor sign-in (M10): a new key, turning it on with a code, turning
/// it off with a code, and new recovery codes. Turning it on or off renews the security stamp,
/// which ends the user's other sessions; this one is signed in again.
/// </summary>
public static class TwoFactorEndpoints
{
    public const string TwoFactorOn = "TWO_FACTOR_ON";

    public const string TwoFactorOff = "TWO_FACTOR_OFF";

    /// <summary>The audit log's words when a user turns it on.</summary>
    internal const string TurnedOn = "Turned on two-factor sign-in.";

    public static RouteGroupBuilder MapTwoFactor(this RouteGroupBuilder auth)
    {
        var twoFactor = auth.MapGroup("/two-factor");

        twoFactor.MapGet("", StatusAsync).WithName("GetTwoFactor");
        twoFactor.MapPost("/key", NewKeyAsync)
            .WithName("NewAuthenticatorKey")
            .ProducesProblem(StatusCodes.Status409Conflict);
        twoFactor.MapPost("", EnableAsync)
            .WithName("EnableTwoFactor")
            .WithValidation<TwoFactorCodeRequest>()
            .ProducesProblem(StatusCodes.Status409Conflict);
        twoFactor.MapDelete("", DisableAsync)
            .WithName("DisableTwoFactor")
            .WithValidation<TwoFactorCodeRequest>()
            .ProducesProblem(StatusCodes.Status409Conflict);
        twoFactor.MapPost("/recovery-codes", RenewRecoveryCodesAsync)
            .WithName("RenewRecoveryCodes")
            .ProducesProblem(StatusCodes.Status409Conflict);

        return auth;
    }

    private static async Task<Results<Ok<TwoFactorStatus>, ProblemHttpResult>> StatusAsync(
        HttpContext http, UserManager<AppUser> users)
    {
        var user = await users.GetUserAsync(http.User);
        if (user is null)
        {
            return NotSignedIn();
        }

        return TypedResults.Ok(new TwoFactorStatus(user.TwoFactorEnabled, await users.CountRecoveryCodesAsync(user)));
    }

    /// <summary>A new key, while two-factor sign-in is off; the code that turns it on must come from this key.</summary>
    private static async Task<Results<Ok<AuthenticatorKeyResponse>, ProblemHttpResult>> NewKeyAsync(
        HttpContext http, UserManager<AppUser> users, SignInManager<AppUser> signIn)
    {
        var user = await users.GetUserAsync(http.User);
        if (user is null)
        {
            return NotSignedIn();
        }

        if (user.TwoFactorEnabled)
        {
            return ApiProblem.Conflict(TwoFactorOn, "Two-factor sign-in is already on.", "Turn it off before getting a new key.");
        }

        // A new key renews the security stamp, so this session is signed in again.
        Check(await users.ResetAuthenticatorKeyAsync(user));
        await signIn.RefreshSignInAsync(user);
        var key = await users.GetAuthenticatorKeyAsync(user) ?? string.Empty;
        return TypedResults.Ok(new AuthenticatorKeyResponse(
            TwoFactorCodes.FormatKey(key), TwoFactorCodes.AuthenticatorUri(user.Email ?? string.Empty, key)));
    }

    private static async Task<Results<Ok<RecoveryCodesResponse>, ProblemHttpResult, ValidationProblem>> EnableAsync(
        TwoFactorCodeRequest request, HttpContext http, UserManager<AppUser> users, SignInManager<AppUser> signIn, AuditLog audit, CancellationToken ct)
    {
        var user = await users.GetUserAsync(http.User);
        if (user is null)
        {
            return NotSignedIn();
        }

        if (user.TwoFactorEnabled)
        {
            return ApiProblem.Conflict(TwoFactorOn, "Two-factor sign-in is already on.");
        }

        if (await users.GetAuthenticatorKeyAsync(user) is null)
        {
            return ApiProblem.Conflict(TwoFactorOff, "There is no key yet.", "Get a new key and add it to your authenticator app first.");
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
            () => new AuditDraft(AuditKind.TwoFactorEnabled, user.Id, TurnedOn),
            ct));
        await signIn.RefreshSignInAsync(user);
        return TypedResults.Ok(new RecoveryCodesResponse([.. codes]));
    }

    /// <summary>Turning it off takes a code too; the key and the recovery codes stop working.</summary>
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
            return ApiProblem.Conflict(TwoFactorOff, "Two-factor sign-in is already off.");
        }

        if (!await VerifyAsync(users, user, request.Code))
        {
            return ApiProblem.Validation("code", "The code is not right.");
        }

        Check(await audit.ChangeAsync(
            async () =>
            {
                await TurnOffAsync(users, user);
                return IdentityResult.Success;
            },
            () => new AuditDraft(AuditKind.TwoFactorDisabled, user.Id, "Turned off two-factor sign-in."),
            ct));
        await signIn.RefreshSignInAsync(user);
        return TypedResults.NoContent();
    }

    /// <summary>Ten new recovery codes; the old ones stop working.</summary>
    private static async Task<Results<Ok<RecoveryCodesResponse>, ProblemHttpResult>> RenewRecoveryCodesAsync(
        HttpContext http, UserManager<AppUser> users, AuditLog audit, CancellationToken ct)
    {
        var user = await users.GetUserAsync(http.User);
        if (user is null)
        {
            return NotSignedIn();
        }

        if (!user.TwoFactorEnabled)
        {
            return ApiProblem.Conflict(TwoFactorOff, "Two-factor sign-in is off.", "Turn it on to get recovery codes.");
        }

        IEnumerable<string> codes = [];
        Check(await audit.ChangeAsync(
            async () =>
            {
                codes = await users.GenerateNewTwoFactorRecoveryCodesAsync(user, TwoFactorCodes.RecoveryCodeCount) ?? [];
                return IdentityResult.Success;
            },
            () => new AuditDraft(AuditKind.RecoveryCodesRenewed, user.Id, "Got new recovery codes."),
            ct));
        return TypedResults.Ok(new RecoveryCodesResponse([.. codes]));
    }

    /// <summary>
    /// Turns two-factor sign-in off, for the user or for an admin: a new key nobody has replaces the
    /// old one, and no recovery codes are left. Renews the security stamp.
    /// </summary>
    internal static async Task TurnOffAsync(UserManager<AppUser> users, AppUser user)
    {
        Check(await users.SetTwoFactorEnabledAsync(user, false));
        Check(await users.ResetAuthenticatorKeyAsync(user));
        _ = await users.GenerateNewTwoFactorRecoveryCodesAsync(user, 0);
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
