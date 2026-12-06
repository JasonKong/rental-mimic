using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using RentalMimic.Api.Infrastructure.Security;

namespace RentalMimic.IntegrationTests.Infrastructure;

/// <summary>Creates roles and users through Identity, the way the application does.</summary>
public static class TestUsers
{
    /// <summary>The password of every test user. It only exists in the test database.</summary>
    public const string Password = "Test-password-1";

    public static async Task<AppUser> CreateUserAsync(
        this ApiFactory api, string email, UserRole role, int? homeBranchId = null, int? regionId = null)
    {
        await using var scope = api.Services.CreateAsyncScope();
        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<int>>>();
        var roleName = role.ToString();
        if (!await roles.RoleExistsAsync(roleName))
        {
            Check(await roles.CreateAsync(new IdentityRole<int>(roleName)));
        }

        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var user = new AppUser
        {
            UserName = email,
            Email = email,
            DisplayName = email.Split('@')[0],
            HomeBranchId = homeBranchId,
            RegionId = regionId,
        };
        Check(await users.CreateAsync(user, Password));
        Check(await users.AddToRoleAsync(user, roleName));
        return user;
    }

    private static void Check(IdentityResult result) =>
        Assert.True(result.Succeeded, string.Join("; ", result.Errors.Select(e => e.Description)));
}
