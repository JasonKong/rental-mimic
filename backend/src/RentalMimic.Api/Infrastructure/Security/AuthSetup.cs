using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using RentalMimic.Api.Infrastructure.Data;

namespace RentalMimic.Api.Infrastructure.Security;

public static class AuthSetup
{
    public const string CookieName = "rm_auth";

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
            })
            .AddRoles<IdentityRole<int>>()
            .AddEntityFrameworkStores<AppDbContext>()
            .AddSignInManager()
            .AddClaimsPrincipalFactory<AppUserClaimsFactory>();

        services.AddAuthentication(IdentityConstants.ApplicationScheme).AddIdentityCookies();
        services.ConfigureApplicationCookie(options =>
        {
            options.Cookie.Name = CookieName;
            options.Cookie.HttpOnly = true;
            options.Cookie.SameSite = SameSiteMode.Strict;
            // In Development the browser reaches the API through Vite's proxy over plain HTTP, and
            // the demo container serves http://localhost; anywhere else the cookie is HTTPS only.
            options.Cookie.SecurePolicy = environment.IsDevelopment() || environment.IsDemo()
                ? CookieSecurePolicy.SameAsRequest
                : CookieSecurePolicy.Always;
            options.ExpireTimeSpan = TimeSpan.FromHours(10);
            options.SlidingExpiration = true;
            // An API answers 401/403; it never redirects to a sign-in page.
            options.Events.OnRedirectToLogin = context => SetStatus(context.Response, StatusCodes.Status401Unauthorized);
            options.Events.OnRedirectToAccessDenied = context => SetStatus(context.Response, StatusCodes.Status403Forbidden);
        });

        services.AddSingleton<IAuthorizationHandler, BranchScopeHandler>();
        services.AddAuthorizationBuilder()
            .SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build())
            .AddPolicy(Policies.Admin, policy => policy.RequireRole(nameof(UserRole.Admin)))
            .AddPolicy(Policies.ManageBranch, policy => policy.AddRequirements(new ScopeRequirement(Policies.ManageBranch)))
            .AddPolicy(Policies.ManageRegion, policy => policy.AddRequirements(new ScopeRequirement(Policies.ManageRegion)))
            .AddPolicy(Policies.WorkAtBranch, policy => policy.AddRequirements(new ScopeRequirement(Policies.WorkAtBranch)));

        return services;
    }

    private static Task SetStatus(HttpResponse response, int status)
    {
        response.StatusCode = status;
        return Task.CompletedTask;
    }
}

/// <summary>Adds the home branch and region to the cookie, next to Identity's id, name and role claims.</summary>
public sealed class AppUserClaimsFactory(
    UserManager<AppUser> userManager,
    RoleManager<IdentityRole<int>> roleManager,
    IOptions<IdentityOptions> options)
    : UserClaimsPrincipalFactory<AppUser, IdentityRole<int>>(userManager, roleManager, options)
{
    protected override async Task<ClaimsIdentity> GenerateClaimsAsync(AppUser user)
    {
        var identity = await base.GenerateClaimsAsync(user);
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
