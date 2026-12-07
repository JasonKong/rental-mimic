using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace RentalMimic.Api.Infrastructure.Security;

/// <summary>Identity's sign-in, except that a disabled user can neither sign in nor keep a session (M10).</summary>
public sealed class AppSignInManager(
    UserManager<AppUser> userManager,
    IHttpContextAccessor contextAccessor,
    IUserClaimsPrincipalFactory<AppUser> claimsFactory,
    IOptions<IdentityOptions> optionsAccessor,
    ILogger<SignInManager<AppUser>> logger,
    IAuthenticationSchemeProvider schemes,
    IUserConfirmation<AppUser> confirmation)
    : SignInManager<AppUser>(userManager, contextAccessor, claimsFactory, optionsAccessor, logger, schemes, confirmation)
{
    /// <summary>A disabled user gets <see cref="SignInResult.NotAllowed"/>, which the API answers like a wrong password.</summary>
    public override async Task<bool> CanSignInAsync(AppUser user) =>
        user.IsActive && await base.CanSignInAsync(user);

    /// <summary>Disabling renews the security stamp too; this also stops a session if a stamp was left as it was.</summary>
    public override async Task<AppUser?> ValidateSecurityStampAsync(ClaimsPrincipal? principal) =>
        await base.ValidateSecurityStampAsync(principal) is { IsActive: true } user ? user : null;
}

/// <summary>
/// Checks the cookie against the user's security stamp on every request and builds its claims
/// again from the user (M10). Identity's own validator checks only after an interval, measured
/// on the app's clock, which the tests and the demo hold still.
/// </summary>
public sealed class AppSecurityStampValidator(SignInManager<AppUser> signIn) : ISecurityStampValidator
{
    public async Task ValidateAsync(CookieValidatePrincipalContext context)
    {
        // Only staff sign in with this cookie; a customer login (M12) never passes.
        var user = await signIn.ValidateSecurityStampAsync(context.Principal);
        if (user is not { Kind: UserKind.Staff })
        {
            context.RejectPrincipal();
            await signIn.SignOutAsync();
            return;
        }

        context.ReplacePrincipal(await signIn.CreateUserPrincipalAsync(user));
    }
}
