using Microsoft.AspNetCore.Identity;

namespace RentalMimic.Api.Infrastructure.Security;

/// <summary>
/// A user of either kind (M12). A staff user has exactly one role; staff have a home branch,
/// region managers a region, and both are copied into the sign-in cookie as claims (see
/// <see cref="AppClaims"/>). A customer login signs in to the storefront only: it has no role,
/// branch or region, and once its email is confirmed it belongs to one account customer.
/// </summary>
public sealed class AppUser : IdentityUser<int>
{
    public UserKind Kind { get; set; } = UserKind.Staff;

    /// <summary>A customer login's customer, set once its email is confirmed; always null for staff.</summary>
    public int? CustomerId { get; set; }

    public string DisplayName { get; set; } = string.Empty;

    public int? HomeBranchId { get; set; }

    public int? RegionId { get; set; }

    /// <summary>A disabled user cannot sign in, and their sessions stop at their next request (M10).</summary>
    public bool IsActive { get; set; } = true;

    /// <summary>
    /// When a customer closed their own login on the storefront (M12); it is disabled from then
    /// on. A customer login that is disabled without it was locked by staff.
    /// </summary>
    public DateTimeOffset? ClosedAt { get; set; }
}

/// <summary>Who a user is: one of the staff, or a customer signing in to the storefront (M12).</summary>
public enum UserKind
{
    Staff,
    Customer,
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

    /// <summary>Locking and unlocking customers' online logins (M12): admins and region managers.</summary>
    public const string ManageCustomerLogins = "manage-customer-logins";

    /// <summary>Opening hours and closures of one branch, and the status of its assets. Resource: <see cref="BranchRef"/>.</summary>
    public const string ManageBranch = "manage-branch";

    /// <summary>Closures for a whole region. Resource: <see cref="RegionRef"/>.</summary>
    public const string ManageRegion = "manage-region";

    /// <summary>Orders and bookings at one branch. Resource: <see cref="BranchRef"/>.</summary>
    public const string WorkAtBranch = "work-at-branch";
}
