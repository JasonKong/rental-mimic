using System.Net;
using System.Net.Http.Json;
using RentalMimic.Api.Infrastructure.Errors;
using RentalMimic.Api.Infrastructure.Http;
using RentalMimic.Api.Infrastructure.Security;
using RentalMimic.Api.Modules.Auth;
using RentalMimic.IntegrationTests.Infrastructure;
using static RentalMimic.IntegrationTests.Infrastructure.ProblemDetailsTests;

namespace RentalMimic.IntegrationTests.Auth;

/// <summary>User management (M10): what an admin changes, the rules about one's own account, and sessions.</summary>
public sealed class UserTests(ApiFactory api) : ApiTest(api)
{
    private const string NewPassword = "Another-password-2";

    [Fact]
    public async Task Admins_list_users_by_name_with_search_and_filters()
    {
        var world = await Api.CreateWorldAsync();
        using var admin = await SignedInClientAsync(TestData.AdminEmail);
        await admin.SendJsonAsync(HttpMethod.Post, $"/api/users/{world.AustraliaManager.Id}/disable");

        var all = await ListAsync(admin, "");
        var managers = await ListAsync(admin, "?role=RegionManager");
        var search = await ListAsync(admin, "?q=NORTH");
        var disabled = await ListAsync(admin, "?active=false");

        Assert.Equal(["admin", "akl.staff", "aus.manager", "north.manager"], all.Items.Select(u => u.DisplayName));
        Assert.Equal(4, all.Total);
        Assert.Equal(["aus.manager", "north.manager"], managers.Items.Select(u => u.DisplayName));
        var north = Assert.Single(search.Items);
        Assert.Equal((UserRole.RegionManager, world.North.Id, "North", true), (north.Role, north.RegionId, north.RegionName, north.IsActive));
        Assert.Equal(world.AustraliaManager.Id, Assert.Single(disabled.Items).Id);
    }

    [Fact]
    public async Task An_admin_creates_a_staff_member_who_then_signs_in()
    {
        var world = await Api.CreateWorldAsync();
        using var admin = await SignedInClientAsync(TestData.AdminEmail);

        var response = await admin.SendJsonAsync(HttpMethod.Post, "/api/users", new
        {
            email = " new.staff@example.test ",
            displayName = " Mere Tane ",
            role = "Staff",
            password = NewPassword,
            homeBranchId = world.Auckland.Id,
        });

        var created = await response.ReadOkJsonAsync<UserResponse>(HttpStatusCode.Created);
        Assert.Equal($"/api/users/{created.Id}", response.Headers.Location?.OriginalString);
        Assert.Equal($"\"{created.Version}\"", response.Headers.ETag?.Tag);
        Assert.Equal(
            ("new.staff@example.test", "Mere Tane", UserRole.Staff, world.Auckland.Id, "AKL01", true, false),
            (created.Email, created.DisplayName, created.Role, created.HomeBranchId, created.HomeBranchCode, created.IsActive, created.TwoFactorEnabled));

        using var staff = CreateClient();
        var login = await staff.PostAsJsonAsync("/api/auth/login", new { email = "new.staff@example.test", password = NewPassword }, Ct);
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
    }

    public static TheoryData<string, string, int?, int?, string> MisplacedUsers() => new()
    {
        { "staff without a branch", "Staff", null, null, "homeBranchId" },
        { "staff with a region", "Staff", 0, 0, "regionId" },
        { "a manager without a region", "RegionManager", null, null, "regionId" },
        { "a manager with a branch", "RegionManager", 0, 0, "homeBranchId" },
        { "an admin with a branch", "Admin", 0, null, "homeBranchId" },
        { "an admin with a region", "Admin", null, 0, "regionId" },
    };

    /// <summary>Branch and region ids of 0 stand for the world's Auckland and North.</summary>
    [Theory]
    [MemberData(nameof(MisplacedUsers))]
    public async Task Staff_need_a_branch_managers_a_region_and_admins_neither(
        string why, string role, int? branch, int? region, string field)
    {
        _ = why;
        var world = await Api.CreateWorldAsync();
        using var admin = await SignedInClientAsync(TestData.AdminEmail);

        var response = await admin.SendJsonAsync(HttpMethod.Post, "/api/users", new
        {
            email = "someone@example.test",
            displayName = "Someone",
            role,
            password = NewPassword,
            homeBranchId = branch is null ? (int?)null : world.Auckland.Id,
            regionId = region is null ? (int?)null : world.North.Id,
        });

        await AssertFieldError(response, field);
    }

    [Theory]
    [InlineData("akl.staff@example.test", "Long-enough-1", "email")]
    [InlineData("AKL.STAFF@example.test", "Long-enough-1", "email")]
    [InlineData("someone@example.test", "short", "password")]
    [InlineData("someone@example.test", "nouppercase-or-digit", "password")]
    public async Task A_taken_email_or_a_weak_password_is_a_field_error(string email, string password, string field)
    {
        var world = await Api.CreateWorldAsync();
        using var admin = await SignedInClientAsync(TestData.AdminEmail);

        var response = await admin.SendJsonAsync(HttpMethod.Post, "/api/users", new
        {
            email,
            displayName = "Someone",
            role = "Staff",
            password,
            homeBranchId = world.Hamilton.Id,
        });

        await AssertFieldError(response, field);
        Assert.Equal(4, await Api.QueryAsync(db => Task.FromResult(db.Users.Count())));
    }

    [Fact]
    public async Task A_change_needs_the_version_that_was_read()
    {
        var world = await Api.CreateWorldAsync();
        using var admin = await SignedInClientAsync(TestData.AdminEmail);
        var url = $"/api/users/{world.AucklandStaff.Id}";
        var version = (await admin.GetAsync(new Uri(url, UriKind.Relative), Ct)).Headers.ETag?.Tag;
        var change = Change(world.AucklandStaff, "Staff", homeBranchId: world.Hamilton.Id);

        var missing = await admin.SendJsonAsync(HttpMethod.Put, url, change);
        var first = await admin.SendJsonAsync(HttpMethod.Put, url, change, version);
        var stale = await admin.SendJsonAsync(HttpMethod.Put, url, change, version);

        await AssertProblem(missing, HttpStatusCode.PreconditionRequired, ErrorCodes.VersionRequired);
        var changed = await first.ReadOkJsonAsync<UserResponse>();
        Assert.Equal((world.Hamilton.Id, "HAM01"), (changed.HomeBranchId, changed.HomeBranchCode));
        Assert.NotEqual(version, first.Headers.ETag?.Tag);
        await AssertProblem(stale, HttpStatusCode.PreconditionFailed, ErrorCodes.StaleVersion);
    }

    [Fact]
    public async Task A_new_role_reaches_the_users_open_session_at_its_next_request()
    {
        var world = await Api.CreateWorldAsync();
        using var admin = await SignedInClientAsync(TestData.AdminEmail);
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        var before = await staff.GetAsync(new Uri("/api/users", UriKind.Relative), Ct);

        var change = await admin.SendJsonAsync(
            HttpMethod.Put, $"/api/users/{world.AucklandStaff.Id}", Change(world.AucklandStaff, "Admin"), await VersionAsync(admin, world.AucklandStaff.Id));
        var after = await staff.GetAsync(new Uri("/api/users", UriKind.Relative), Ct);

        Assert.Equal(HttpStatusCode.Forbidden, before.StatusCode);
        Assert.Equal(HttpStatusCode.OK, change.StatusCode);
        Assert.Equal(HttpStatusCode.OK, after.StatusCode);
    }

    [Fact]
    public async Task A_new_name_keeps_the_users_sessions()
    {
        var world = await Api.CreateWorldAsync();
        using var admin = await SignedInClientAsync(TestData.AdminEmail);
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);

        await admin.SendJsonAsync(
            HttpMethod.Put,
            $"/api/users/{world.AucklandStaff.Id}",
            Change(world.AucklandStaff, "Staff", displayName: "Aroha Ngata"),
            await VersionAsync(admin, world.AucklandStaff.Id));
        var me = await staff.GetFromJsonAsync<MeResponse>("/api/auth/me", Json, Ct);

        Assert.Equal("Aroha Ngata", me?.DisplayName);
    }

    [Fact]
    public async Task An_admin_changes_their_own_name_but_not_their_own_role()
    {
        var world = await Api.CreateWorldAsync();
        using var admin = await SignedInClientAsync(TestData.AdminEmail);
        var url = $"/api/users/{world.Admin.Id}";

        var role = await admin.SendJsonAsync(
            HttpMethod.Put, url, Change(world.Admin, "RegionManager", regionId: world.North.Id), await VersionAsync(admin, world.Admin.Id));
        var name = await admin.SendJsonAsync(
            HttpMethod.Put, url, Change(world.Admin, "Admin", displayName: "Head Office"), await VersionAsync(admin, world.Admin.Id));

        await AssertFieldError(role, "role");
        Assert.Equal("Head Office", (await name.ReadOkJsonAsync<UserResponse>()).DisplayName);
    }

    [Fact]
    public async Task An_admin_cannot_disable_themselves()
    {
        var world = await Api.CreateWorldAsync();
        using var admin = await SignedInClientAsync(TestData.AdminEmail);

        var response = await admin.SendJsonAsync(HttpMethod.Post, $"/api/users/{world.Admin.Id}/disable");

        await AssertProblem(response, HttpStatusCode.Conflict, UserEndpoints.CannotChangeOwnAccess);
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync(new Uri("/api/auth/me", UriKind.Relative), Ct)).StatusCode);
    }

    [Fact]
    public async Task A_disabled_user_gets_the_same_401_as_a_wrong_password_and_their_session_ends()
    {
        var world = await Api.CreateWorldAsync();
        using var admin = await SignedInClientAsync(TestData.AdminEmail);
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);

        var disabled = await (await admin.SendJsonAsync(HttpMethod.Post, $"/api/users/{world.AucklandStaff.Id}/disable"))
            .ReadOkJsonAsync<UserResponse>();
        var nextRequest = await staff.GetAsync(new Uri("/api/auth/me", UriKind.Relative), Ct);
        using var other = CreateClient();
        var login = await other.PostAsJsonAsync("/api/auth/login", new { email = TestData.AucklandStaffEmail, password = TestUsers.Password }, Ct);

        Assert.False(disabled.IsActive);
        await AssertProblem(nextRequest, HttpStatusCode.Unauthorized, ErrorCodes.Unauthenticated);
        await AssertProblem(login, HttpStatusCode.Unauthorized, AuthEndpoints.InvalidCredentials);
    }

    [Fact]
    public async Task An_enabled_user_signs_in_again()
    {
        var world = await Api.CreateWorldAsync();
        using var admin = await SignedInClientAsync(TestData.AdminEmail);
        await admin.SendJsonAsync(HttpMethod.Post, $"/api/users/{world.AucklandStaff.Id}/disable");

        var enabled = await (await admin.SendJsonAsync(HttpMethod.Post, $"/api/users/{world.AucklandStaff.Id}/enable"))
            .ReadOkJsonAsync<UserResponse>();
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);

        Assert.True(enabled.IsActive);
        Assert.Equal(HttpStatusCode.OK, (await staff.GetAsync(new Uri("/api/auth/me", UriKind.Relative), Ct)).StatusCode);
    }

    [Fact]
    public async Task Setting_a_password_ends_the_users_sessions_and_lifts_a_lockout()
    {
        var world = await Api.CreateWorldAsync();
        using var admin = await SignedInClientAsync(TestData.AdminEmail);
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        using var other = CreateClient();
        for (var attempt = 0; attempt < 5; attempt++)
        {
            await LoginAsync(other, TestData.AucklandStaffEmail, "Wrong-password-1");
        }

        var url = $"/api/users/{world.AucklandStaff.Id}";
        var locked = await admin.GetFromJsonAsync<UserResponse>(url, Json, Ct);
        var weak = await admin.SendJsonAsync(HttpMethod.Post, url + "/password", new { password = "short" });
        var set = await (await admin.SendJsonAsync(HttpMethod.Post, url + "/password", new { password = NewPassword }))
            .ReadOkJsonAsync<UserResponse>();
        var oldSession = await staff.GetAsync(new Uri("/api/auth/me", UriKind.Relative), Ct);
        var oldPassword = await LoginAsync(other, TestData.AucklandStaffEmail, TestUsers.Password);
        var newPassword = await LoginAsync(other, TestData.AucklandStaffEmail, NewPassword);

        Assert.True(locked?.IsLockedOut);
        await AssertFieldError(weak, "password");
        Assert.False(set.IsLockedOut);
        Assert.Equal(HttpStatusCode.Unauthorized, oldSession.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, oldPassword.StatusCode);
        Assert.Equal(HttpStatusCode.OK, newPassword.StatusCode);
    }

    [Fact]
    public async Task Changing_ones_own_password_keeps_this_session_and_ends_the_others()
    {
        await Api.CreateWorldAsync();
        using var here = await SignedInClientAsync(TestData.AucklandStaffEmail);
        using var elsewhere = await SignedInClientAsync(TestData.AucklandStaffEmail);

        var changed = await here.SendJsonAsync(
            HttpMethod.Put, "/api/auth/password", new { currentPassword = TestUsers.Password, newPassword = NewPassword });
        var thisSession = await here.GetAsync(new Uri("/api/auth/me", UriKind.Relative), Ct);
        var otherSession = await elsewhere.GetAsync(new Uri("/api/auth/me", UriKind.Relative), Ct);
        using var fresh = CreateClient();
        var login = await LoginAsync(fresh, TestData.AucklandStaffEmail, NewPassword);

        Assert.Equal(HttpStatusCode.NoContent, changed.StatusCode);
        Assert.Equal(HttpStatusCode.OK, thisSession.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, otherSession.StatusCode);
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
    }

    [Theory]
    [InlineData("Wrong-password-1", NewPassword, "currentPassword")]
    [InlineData(TestUsers.Password, "short", "newPassword")]
    [InlineData(TestUsers.Password, "", "newPassword")]
    public async Task A_wrong_current_password_or_a_weak_new_one_is_a_field_error(string current, string next, string field)
    {
        await Api.CreateWorldAsync();
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);

        var response = await staff.SendJsonAsync(
            HttpMethod.Put, "/api/auth/password", new { currentPassword = current, newPassword = next });

        await AssertFieldError(response, field);
        Assert.Equal(HttpStatusCode.OK, (await staff.GetAsync(new Uri("/api/auth/me", UriKind.Relative), Ct)).StatusCode);
    }

    [Fact]
    public async Task Changing_a_password_needs_a_session()
    {
        await Api.CreateWorldAsync();
        using var anonymous = CreateClient();

        var response = await anonymous.SendJsonAsync(
            HttpMethod.Put, "/api/auth/password", new { currentPassword = TestUsers.Password, newPassword = NewPassword });

        await AssertProblem(response, HttpStatusCode.Unauthorized, ErrorCodes.Unauthenticated);
    }

    private static async Task<PagedResult<UserSummary>> ListAsync(HttpClient client, string query) =>
        await (await client.SendJsonAsync(HttpMethod.Get, "/api/users" + query)).ReadOkJsonAsync<PagedResult<UserSummary>>();

    private static async Task<string?> VersionAsync(HttpClient admin, int id) =>
        (await admin.GetAsync(new Uri($"/api/users/{id}", UriKind.Relative), Ct)).Headers.ETag?.Tag;

    private static Task<HttpResponseMessage> LoginAsync(HttpClient client, string email, string password) =>
        client.PostAsJsonAsync("/api/auth/login", new LoginRequest(email, password), Ct);

    private static object Change(AppUser user, string role, int? homeBranchId = null, int? regionId = null, string? displayName = null) => new
    {
        displayName = displayName ?? user.DisplayName,
        role,
        homeBranchId = role == "Staff" ? homeBranchId ?? user.HomeBranchId : null,
        regionId = role == "RegionManager" ? regionId ?? user.RegionId : null,
    };
}
