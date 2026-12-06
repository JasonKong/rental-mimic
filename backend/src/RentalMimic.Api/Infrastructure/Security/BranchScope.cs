using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;

namespace RentalMimic.Api.Infrastructure.Security;

/// <summary>A branch, as far as authorization needs to know it.</summary>
public sealed record BranchRef(int BranchId, int RegionId);

/// <summary>A region, as far as authorization needs to know it.</summary>
public sealed record RegionRef(int RegionId);

/// <summary>Who the signed-in user is and where they may act, read from the cookie's claims.</summary>
public sealed record UserScope(int UserId, UserRole Role, int? HomeBranchId, int? RegionId)
{
    public static UserScope? From(ClaimsPrincipal principal)
    {
        if (principal.Identity?.IsAuthenticated != true
            || !TryInt(principal.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
        {
            return null;
        }

        UserRole? role = null;
        foreach (var candidate in Enum.GetValues<UserRole>())
        {
            if (principal.IsInRole(candidate.ToString()))
            {
                role = candidate;
                break;
            }
        }

        if (role is null)
        {
            return null;
        }

        return new UserScope(
            userId,
            role.Value,
            TryInt(principal.FindFirstValue(AppClaims.HomeBranch), out var branch) ? branch : null,
            TryInt(principal.FindFirstValue(AppClaims.Region), out var region) ? region : null);
    }

    private static bool TryInt(string? value, out int result) =>
        int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out result);
}

/// <summary>
/// The scope rules from the design's Authorization table, as pure functions.
/// Reading branches, regions and the catalogue is open to every signed-in user and is not here.
/// </summary>
public static class BranchScopeRules
{
    public static bool CanManageBranch(UserScope user, BranchRef branch) => user.Role switch
    {
        UserRole.Admin => true,
        UserRole.RegionManager => user.RegionId == branch.RegionId,
        _ => false,
    };

    public static bool CanManageRegion(UserScope user, RegionRef region) => user.Role switch
    {
        UserRole.Admin => true,
        UserRole.RegionManager => user.RegionId == region.RegionId,
        _ => false,
    };

    public static bool CanWorkAtBranch(UserScope user, BranchRef branch) => user.Role switch
    {
        UserRole.Admin => true,
        UserRole.RegionManager => user.RegionId == branch.RegionId,
        UserRole.Staff => user.HomeBranchId == branch.BranchId,
        _ => false,
    };
}

public sealed class ScopeRequirement(string policy) : IAuthorizationRequirement
{
    public string Policy { get; } = policy;
}

/// <summary>Resource-based authorization: <c>IAuthorizationService.AuthorizeAsync(user, resource, policy)</c>.</summary>
public sealed class BranchScopeHandler : AuthorizationHandler<ScopeRequirement>
{
    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, ScopeRequirement requirement)
    {
        var user = UserScope.From(context.User);
        var allowed = (user, requirement.Policy, context.Resource) switch
        {
            (null, _, _) => false,
            (_, Policies.ManageBranch, BranchRef branch) => BranchScopeRules.CanManageBranch(user, branch),
            (_, Policies.ManageRegion, RegionRef region) => BranchScopeRules.CanManageRegion(user, region),
            (_, Policies.WorkAtBranch, BranchRef branch) => BranchScopeRules.CanWorkAtBranch(user, branch),
            _ => false,
        };

        if (allowed)
        {
            context.Succeed(requirement);
        }

        return Task.CompletedTask;
    }
}

public static class AuthorizationServiceExtensions
{
    public static async Task<bool> IsAllowedAsync(
        this IAuthorizationService authorization, ClaimsPrincipal user, object resource, string policy) =>
        (await authorization.AuthorizeAsync(user, resource, policy)).Succeeded;
}
