using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;

namespace RentalMimic.Api.Infrastructure.Security;

/// <summary>
/// Customers' sessions on the storefront (M12): a cookie scheme of their own beside the staff
/// cookie, and the policy every signed-in <c>/api/shop</c> endpoint requires.
/// </summary>
/// <remarks>
/// The cookie is <c>SameSite=Lax</c> so that a visitor who follows a link from a search engine or
/// an email is still signed in; a cross-site form cannot use it, because the API takes only JSON.
/// Its path is <c>/api/shop</c>, so the browser sends it nowhere else. Like the staff cookie, it
/// is checked against the login's security stamp on every request: closing the account, a new
/// password or a lock ends its sessions at their next request.
/// </remarks>
public static class ShopSession
{
    public const string Scheme = "Shop";

    public const string CookieName = "rm_shop";

    public const string CookiePath = "/api/shop";

    /// <summary>The policy of the signed-in <c>/api/shop</c> endpoints.</summary>
    public const string Policy = "shop-customer";

    /// <summary>The claim that marks a customer's principal; staff principals never have it.</summary>
    public const string KindClaim = "rm:kind";

    public const string CustomerKind = "customer";

    public static readonly TimeSpan Lifetime = TimeSpan.FromDays(14);

    internal static AuthenticationBuilder AddShopCookie(this AuthenticationBuilder authentication, CookieSecurePolicy securePolicy) =>
        authentication.AddCookie(Scheme, options =>
        {
            options.Cookie.Name = CookieName;
            options.Cookie.Path = CookiePath;
            options.Cookie.HttpOnly = true;
            options.Cookie.SameSite = SameSiteMode.Lax;
            options.Cookie.SecurePolicy = securePolicy;
            options.ExpireTimeSpan = Lifetime;
            options.SlidingExpiration = true;
            // An API answers 401/403; it never redirects to a sign-in page.
            options.Events.OnRedirectToLogin = context => SetStatus(context.Response, StatusCodes.Status401Unauthorized);
            options.Events.OnRedirectToAccessDenied = context => SetStatus(context.Response, StatusCodes.Status403Forbidden);
            options.Events.OnValidatePrincipal = ValidateAsync;
        });

    /// <summary>The <c>Shop</c> scheme only, and a principal marked as a customer's.</summary>
    internal static AuthorizationPolicy CustomerPolicy() =>
        new AuthorizationPolicyBuilder(Scheme)
            .RequireAuthenticatedUser()
            .RequireClaim(KindClaim, CustomerKind)
            .Build();

    /// <summary>Signs the customer login in with a cookie that lasts <see cref="Lifetime"/> from its last use.</summary>
    public static Task SignInAsync(HttpContext http, AppUser user, IdentityOptions options) =>
        http.SignInAsync(Scheme, Principal(user, options), new AuthenticationProperties { IsPersistent = true });

    public static Task SignOutAsync(HttpContext http) => http.SignOutAsync(Scheme);

    /// <summary>The id of the customer login the request's <c>Shop</c> cookie names, if it is still valid.</summary>
    public static async Task<int?> UserIdAsync(HttpContext http, IdentityOptions options)
    {
        var result = await http.AuthenticateAsync(Scheme);
        var id = result.Principal?.FindFirstValue(options.ClaimsIdentity.UserIdClaimType);
        return int.TryParse(id, CultureInfo.InvariantCulture, out var userId) ? userId : null;
    }

    /// <summary>The same check as staff cookies (M10), and only a customer login passes it.</summary>
    private static async Task ValidateAsync(CookieValidatePrincipalContext context)
    {
        var signIn = context.HttpContext.RequestServices.GetRequiredService<SignInManager<AppUser>>();
        if (await signIn.ValidateSecurityStampAsync(context.Principal) is { Kind: UserKind.Customer } user)
        {
            context.ReplacePrincipal(Principal(user, signIn.Options));
            return;
        }

        context.RejectPrincipal();
        await context.HttpContext.SignOutAsync(Scheme);
    }

    private static ClaimsPrincipal Principal(AppUser user, IdentityOptions options)
    {
        var types = options.ClaimsIdentity;
        var identity = new ClaimsIdentity(Scheme, types.UserNameClaimType, types.RoleClaimType);
        identity.AddClaim(new Claim(types.UserIdClaimType, user.Id.ToString(CultureInfo.InvariantCulture)));
        identity.AddClaim(new Claim(types.UserNameClaimType, user.UserName ?? string.Empty));
        identity.AddClaim(new Claim(types.EmailClaimType, user.Email ?? string.Empty));
        identity.AddClaim(new Claim(types.SecurityStampClaimType, user.SecurityStamp ?? string.Empty));
        identity.AddClaim(new Claim(KindClaim, CustomerKind));
        return new ClaimsPrincipal(identity);
    }

    private static Task SetStatus(HttpResponse response, int status)
    {
        response.StatusCode = status;
        return Task.CompletedTask;
    }
}
