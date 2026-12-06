using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using RentalMimic.Api.Infrastructure.Security;

namespace RentalMimic.UnitTests.Security;

public sealed class BranchScopeTests
{
    // Region 1 has branches 10 and 11; region 2 has branch 20.
    private static readonly BranchRef Branch10 = new(10, 1);
    private static readonly BranchRef Branch11 = new(11, 1);
    private static readonly BranchRef Branch20 = new(20, 2);

    private static readonly UserScope Admin = new(1, UserRole.Admin, null, null);
    private static readonly UserScope Manager1 = new(2, UserRole.RegionManager, null, 1);
    private static readonly UserScope Staff10 = new(3, UserRole.Staff, 10, null);

    [Fact]
    public void An_admin_may_do_anything_anywhere()
    {
        Assert.True(BranchScopeRules.CanManageBranch(Admin, Branch20));
        Assert.True(BranchScopeRules.CanManageRegion(Admin, new RegionRef(2)));
        Assert.True(BranchScopeRules.CanWorkAtBranch(Admin, Branch20));
    }

    [Fact]
    public void A_region_manager_acts_in_their_own_region_only()
    {
        Assert.True(BranchScopeRules.CanManageBranch(Manager1, Branch10));
        Assert.True(BranchScopeRules.CanManageBranch(Manager1, Branch11));
        Assert.True(BranchScopeRules.CanManageRegion(Manager1, new RegionRef(1)));
        Assert.True(BranchScopeRules.CanWorkAtBranch(Manager1, Branch11));

        Assert.False(BranchScopeRules.CanManageBranch(Manager1, Branch20));
        Assert.False(BranchScopeRules.CanManageRegion(Manager1, new RegionRef(2)));
        Assert.False(BranchScopeRules.CanWorkAtBranch(Manager1, Branch20));
    }

    [Fact]
    public void Staff_work_at_their_home_branch_and_manage_nothing()
    {
        Assert.True(BranchScopeRules.CanWorkAtBranch(Staff10, Branch10));

        Assert.False(BranchScopeRules.CanWorkAtBranch(Staff10, Branch11));
        Assert.False(BranchScopeRules.CanManageBranch(Staff10, Branch10));
        Assert.False(BranchScopeRules.CanManageRegion(Staff10, new RegionRef(1)));
    }

    [Fact]
    public void A_region_manager_without_a_region_and_staff_without_a_branch_get_nothing()
    {
        var manager = new UserScope(4, UserRole.RegionManager, null, null);
        var staff = new UserScope(5, UserRole.Staff, null, null);

        Assert.False(BranchScopeRules.CanManageBranch(manager, Branch10));
        Assert.False(BranchScopeRules.CanWorkAtBranch(manager, Branch10));
        Assert.False(BranchScopeRules.CanWorkAtBranch(staff, Branch10));
    }

    [Fact]
    public void A_scope_is_read_from_the_cookie_claims()
    {
        var scope = UserScope.From(Principal("7", "Staff", (AppClaims.HomeBranch, "10")));

        Assert.Equal(new UserScope(7, UserRole.Staff, 10, null), scope);
    }

    [Fact]
    public void There_is_no_scope_without_a_signed_in_user_with_a_known_role()
    {
        Assert.Null(UserScope.From(new ClaimsPrincipal(new ClaimsIdentity())));
        Assert.Null(UserScope.From(Principal("7", role: null)));
        Assert.Null(UserScope.From(Principal("7", "Customer")));
        Assert.Null(UserScope.From(Principal("not-a-number", "Admin")));
    }

    [Theory]
    [InlineData(Policies.ManageBranch, true)]
    [InlineData(Policies.WorkAtBranch, true)]
    [InlineData(Policies.ManageRegion, false)] // A branch is not a region resource.
    public async Task The_handler_applies_the_rule_named_by_the_policy(string policy, bool expected)
    {
        var requirement = new ScopeRequirement(policy);
        var context = new AuthorizationHandlerContext(
            [requirement], Principal("2", "RegionManager", (AppClaims.Region, "1")), Branch10);

        await new BranchScopeHandler().HandleAsync(context);

        Assert.Equal(expected, context.HasSucceeded);
    }

    [Fact]
    public async Task The_handler_refuses_an_anonymous_user()
    {
        var context = new AuthorizationHandlerContext(
            [new ScopeRequirement(Policies.WorkAtBranch)], new ClaimsPrincipal(new ClaimsIdentity()), Branch10);

        await new BranchScopeHandler().HandleAsync(context);

        Assert.False(context.HasSucceeded);
    }

    private static ClaimsPrincipal Principal(string id, string? role, params (string Type, string Value)[] extra)
    {
        List<Claim> claims = [new(ClaimTypes.NameIdentifier, id)];
        if (role is not null)
        {
            claims.Add(new Claim(ClaimTypes.Role, role));
        }

        claims.AddRange(extra.Select(c => new Claim(c.Type, c.Value)));
        return new ClaimsPrincipal(new ClaimsIdentity(claims, authenticationType: "Test"));
    }
}
