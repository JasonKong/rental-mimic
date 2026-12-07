using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using RentalMimic.Api.Infrastructure.Data;

namespace RentalMimic.Api.Infrastructure.Security;

public static class AuthSetup
{
    public const string CookieName = "rm_auth";

    /// <summary>The short-lived cookie between the password and the second step of a two-factor sign-in.</summary>
    public const string TwoFactorCookieName = "rm_2fa";

    public static IServiceCollection AddAuth(this IServiceCollection services, IHostEnvironment environment)
    {
        services
            .AddIdentityCore<AppUser>(options =>
            {
                options.User.RequireUniqueEmail = true;
                options.Password.RequiredLength = 10;
                options.Password.RequireNonAlphanumeric = false;
                options.Lockout.MaxFailedAccessAttempts = 5;
                options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(5);
                // The links in the account emails (M12), each with its own life.
                options.Tokens.EmailConfirmationTokenProvider = ConfirmEmailTokenProvider.Name;
                options.Tokens.PasswordResetTokenProvider = ResetPasswordTokenProvider.Name;
            })
            .AddRoles<IdentityRole<int>>()
            .AddEntityFrameworkStores<AppDbContext>()
            .AddSignInManager<AppSignInManager>()
            .AddTokenProvider<AuthenticatorTokenProvider<AppUser>>(TokenOptions.DefaultAuthenticatorProvider)
            .AddTokenProvider<ConfirmEmailTokenProvider>(ConfirmEmailTokenProvider.Name)
            .AddTokenProvider<ResetPasswordTokenProvider>(ResetPasswordTokenProvider.Name)
            .AddClaimsPrincipalFactory<AppUserClaimsFactory>();

        // The keys that sign the cookies and the emails' links live in the database (M12), so a
        // restart or a second instance neither ends sessions nor breaks a link already sent.
        services.AddDataProtection()
            .SetApplicationName("RentalMimic")
            .PersistKeysToDbContext<AppDbContext>();

        // Every request checks the cookie against the user's security stamp and reads its claims
        // again (M10): a disabled user or a new password ends sessions at once, and a new role,
        // branch or region applies at the next request.
        services.AddScoped<ISecurityStampValidator, AppSecurityStampValidator>();
        // In Development the browser reaches the API through Vite's proxy over plain HTTP, and the
        // demo container serves http://localhost; anywhere else the cookies are HTTPS only.
        var securePolicy = environment.IsDevelopment() || environment.IsDemo()
            ? CookieSecurePolicy.SameAsRequest
            : CookieSecurePolicy.Always;
        // Identity's cookies first: their own settings come before the ones below, which change them.
        var authentication = services.AddAuthentication(IdentityConstants.ApplicationScheme);
        authentication.AddIdentityCookies();
        authentication.AddShopCookie(securePolicy);
        services.Configure<CookieAuthenticationOptions>(IdentityConstants.TwoFactorUserIdScheme, options =>
        {
            options.Cookie.Name = TwoFactorCookieName;
            options.Cookie.HttpOnly = true;
            options.Cookie.SameSite = SameSiteMode.Strict;
            options.Cookie.SecurePolicy = securePolicy;
            options.ExpireTimeSpan = TimeSpan.FromMinutes(5);
            options.SlidingExpiration = false;
        });
        services.ConfigureApplicationCookie(options =>
        {
            options.Cookie.Name = CookieName;
            options.Cookie.HttpOnly = true;
            options.Cookie.SameSite = SameSiteMode.Strict;
            options.Cookie.SecurePolicy = securePolicy;
            options.ExpireTimeSpan = TimeSpan.FromHours(10);
            options.SlidingExpiration = true;
            // An API answers 401/403; it never redirects to a sign-in page.
            options.Events.OnRedirectToLogin = context => SetStatus(context.Response, StatusCodes.Status401Unauthorized);
            options.Events.OnRedirectToAccessDenied = context => SetStatus(context.Response, StatusCodes.Status403Forbidden);
        });

        services.AddSingleton<IAuthorizationHandler, BranchScopeHandler>();
        services.AddAuthorizationBuilder()
            // An endpoint that names no policy is for staff (M12): the staff cookie, and one of the
            // staff roles, which a customer login never has.
            .SetFallbackPolicy(StaffPolicy())
            .SetDefaultPolicy(StaffPolicy())
            .AddPolicy(Policies.Admin, policy => policy.RequireRole(nameof(UserRole.Admin)))
            .AddPolicy(Policies.ManageCustomerLogins, policy => policy.RequireRole(nameof(UserRole.Admin), nameof(UserRole.RegionManager)))
            .AddPolicy(Policies.ManageBranch, policy => policy.AddRequirements(new ScopeRequirement(Policies.ManageBranch)))
            .AddPolicy(Policies.ManageRegion, policy => policy.AddRequirements(new ScopeRequirement(Policies.ManageRegion)))
            .AddPolicy(Policies.WorkAtBranch, policy => policy.AddRequirements(new ScopeRequirement(Policies.WorkAtBranch)))
            .AddPolicy(ShopSession.Policy, ShopSession.CustomerPolicy());

        return services;
    }

    private static AuthorizationPolicy StaffPolicy() =>
        new AuthorizationPolicyBuilder(IdentityConstants.ApplicationScheme)
            .RequireAuthenticatedUser()
            .RequireRole(nameof(UserRole.Admin), nameof(UserRole.RegionManager), nameof(UserRole.Staff))
            .Build();

    private static Task SetStatus(HttpResponse response, int status)
    {
        response.StatusCode = status;
        return Task.CompletedTask;
    }
}

/// <summary>
/// The cookie's claims: Identity's id, name, email, security stamp and role, plus the home branch
/// and region. The request's check reads them again each time, so they come from one read of the
/// user's roles and none of Identity's user or role claims, which the app does not use.
/// </summary>
public sealed class AppUserClaimsFactory(UserManager<AppUser> userManager, IOptions<IdentityOptions> options)
    : UserClaimsPrincipalFactory<AppUser>(userManager, options)
{
    protected override async Task<ClaimsIdentity> GenerateClaimsAsync(AppUser user)
    {
        var types = Options.ClaimsIdentity;
        var identity = new ClaimsIdentity(IdentityConstants.ApplicationScheme, types.UserNameClaimType, types.RoleClaimType);
        identity.AddClaim(new Claim(types.UserIdClaimType, user.Id.ToString(CultureInfo.InvariantCulture)));
        identity.AddClaim(new Claim(types.UserNameClaimType, user.UserName ?? string.Empty));
        if (user.Email is { } email)
        {
            identity.AddClaim(new Claim(types.EmailClaimType, email));
        }

        identity.AddClaim(new Claim(types.SecurityStampClaimType, user.SecurityStamp ?? string.Empty));
        foreach (var role in await UserManager.GetRolesAsync(user))
        {
            identity.AddClaim(new Claim(types.RoleClaimType, role));
        }

        if (user.HomeBranchId is { } branch)
        {
            identity.AddClaim(new Claim(AppClaims.HomeBranch, branch.ToString(CultureInfo.InvariantCulture)));
        }

        if (user.RegionId is { } region)
        {
            identity.AddClaim(new Claim(AppClaims.Region, region.ToString(CultureInfo.InvariantCulture)));
        }

        return identity;
    }
}
