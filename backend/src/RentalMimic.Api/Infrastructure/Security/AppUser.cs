using Microsoft.AspNetCore.Identity;

namespace RentalMimic.Api.Infrastructure.Security;

/// <summary>
/// A staff user. Each user has exactly one role; staff have a home branch, region managers a
/// region. Both are copied into the sign-in cookie as claims (see <see cref="AppClaims"/>).
/// </summary>
public sealed class AppUser : IdentityUser<int>
{
    public string DisplayName { get; set; } = string.Empty;

    public int? HomeBranchId { get; set; }

    public int? RegionId { get; set; }

    /// <summary>A disabled user cannot sign in, and their sessions stop at their next request (M10).</summary>
    public bool IsActive { get; set; } = true;
}

public enum UserRole
{
    Admin,
    RegionManager,
    Staff,
}

public static class AppClaims
{
    public const string HomeBranch = "rm:home_branch";
    public const string Region = "rm:region";
}

public static class Policies
{
    /// <summary>Admin only: regions, branch details, the catalogue, and later price lists.</summary>
    public const string Admin = "admin";

    /// <summary>Opening hours and closures of one branch, and the status of its assets. Resource: <see cref="BranchRef"/>.</summary>
    public const string ManageBranch = "manage-branch";

    /// <summary>Closures for a whole region. Resource: <see cref="RegionRef"/>.</summary>
    public const string ManageRegion = "manage-region";

    /// <summary>Orders and bookings at one branch. Resource: <see cref="BranchRef"/>.</summary>
    public const string WorkAtBranch = "work-at-branch";
}
