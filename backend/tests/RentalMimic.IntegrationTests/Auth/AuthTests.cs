using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using RentalMimic.Api.Infrastructure.Security;
using RentalMimic.Api.Modules.Auth;
using RentalMimic.Api.Modules.Branches;
using RentalMimic.IntegrationTests.Infrastructure;

namespace RentalMimic.IntegrationTests.Auth;

public sealed class AuthTests(ApiFactory api) : ApiTest(api)
{
    private const string StaffEmail = "staff@example.test";

    [Fact]
    public async Task Signing_in_returns_the_user_and_a_strict_http_only_secure_session_cookie()
    {
        var branch = await CreateStaffAsync();
        using var client = CreateClient();

        var response = await LoginAsync(client, StaffEmail, TestUsers.Password);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var login = await response.Content.ReadFromJsonAsync<LoginResponse>(Json, Ct);
        Assert.NotNull(login);
        Assert.False(login.TwoFactorRequired);
        var me = login.User;
        Assert.NotNull(me);
        Assert.Equal((StaffEmail, UserRole.Staff, branch.Id, (int?)null), (me.Email, me.Role, me.HomeBranchId, me.RegionId));

        var cookie = Assert.Single(response.Headers.GetValues("Set-Cookie"));
        var attributes = cookie.Split(';', StringSplitOptions.TrimEntries).Skip(1).Select(a => a.ToLowerInvariant()).ToList();
        Assert.StartsWith(AuthSetup.CookieName + "=", cookie, StringComparison.Ordinal);
        Assert.Contains("httponly", attributes);
        Assert.Contains("secure", attributes);
        Assert.Contains("samesite=strict", attributes);
        Assert.DoesNotContain(attributes, a => a.StartsWith("expires=", StringComparison.Ordinal)); // A session cookie.
    }

    [Fact]
    public async Task Me_returns_the_signed_in_user()
    {
        var region = await Api.CreateRegionAsync("NTH", "North");
        await Api.CreateUserAsync("manager@example.test", UserRole.RegionManager, regionId: region.Id);
        using var client = await SignedInClientAsync("manager@example.test");

        var me = await client.GetFromJsonAsync<MeResponse>("/api/auth/me", Json, Ct);

        Assert.NotNull(me);
        Assert.Equal(("manager", UserRole.RegionManager, (int?)null, region.Id), (me.DisplayName, me.Role, me.HomeBranchId, me.RegionId));
    }

    [Fact]
    public async Task Roles_are_sent_as_names()
    {
        await CreateStaffAsync();
        using var client = await SignedInClientAsync(StaffEmail);

        using var json = JsonDocument.Parse(await client.GetStringAsync(new Uri("/api/auth/me", UriKind.Relative), Ct));

        Assert.Equal("Staff", json.RootElement.GetProperty("role").GetString());
    }

    [Fact]
    public async Task Without_a_session_the_api_answers_401_unauthenticated()
    {
        using var client = CreateClient();

        var response = await client.GetAsync(new Uri("/api/auth/me", UriKind.Relative), Ct);

        await ProblemDetailsTests.AssertProblem(response, HttpStatusCode.Unauthorized, "UNAUTHENTICATED");
    }

    [Fact]
    public async Task Signing_out_ends_the_session()
    {
        await CreateStaffAsync();
        using var client = await SignedInClientAsync(StaffEmail);

        var logout = await client.PostAsync(new Uri("/api/auth/logout", UriKind.Relative), content: null, Ct);
        var me = await client.GetAsync(new Uri("/api/auth/me", UriKind.Relative), Ct);

        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, me.StatusCode);
    }

    [Theory]
    [InlineData(StaffEmail, "Wrong-password-1")]
    [InlineData("nobody@example.test", TestUsers.Password)]
    public async Task A_wrong_password_and_an_unknown_email_get_the_same_401(string email, string password)
    {
        await CreateStaffAsync();
        using var client = CreateClient();

        var response = await LoginAsync(client, email, password);

        await ProblemDetailsTests.AssertProblem(response, HttpStatusCode.Unauthorized, AuthEndpoints.InvalidCredentials);
        Assert.False(response.Headers.Contains("Set-Cookie"));
    }

    [Fact]
    public async Task Five_wrong_passwords_lock_the_account_for_five_minutes()
    {
        await CreateStaffAsync();
        using var client = CreateClient();
        var before = DateTimeOffset.UtcNow;
        for (var attempt = 0; attempt < 5; attempt++)
        {
            await LoginAsync(client, StaffEmail, "Wrong-password-1");
        }

        var after = DateTimeOffset.UtcNow;
        var whileLocked = await LoginAsync(client, StaffEmail, TestUsers.Password);

        await ProblemDetailsTests.AssertProblem(whileLocked, HttpStatusCode.Unauthorized, AuthEndpoints.InvalidCredentials);
        // Identity's lockout reads the system clock, not TimeProvider, so the fake clock cannot
        // move it on; check the stored end instead.
        var lockoutEnd = await LockoutEndAsync(StaffEmail);
        Assert.NotNull(lockoutEnd);
        Assert.InRange(lockoutEnd.Value, before.AddMinutes(5), after.AddMinutes(5));
    }

    [Fact]
    public async Task A_right_password_before_the_fifth_failure_signs_in_and_clears_the_count()
    {
        await CreateStaffAsync();
        using var client = CreateClient();
        for (var attempt = 0; attempt < 4; attempt++)
        {
            await LoginAsync(client, StaffEmail, "Wrong-password-1");
        }

        var success = await LoginAsync(client, StaffEmail, TestUsers.Password);
        var oneMoreFailure = await LoginAsync(client, StaffEmail, "Wrong-password-1");

        Assert.Equal(HttpStatusCode.OK, success.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, oneMoreFailure.StatusCode);
        Assert.Null(await LockoutEndAsync(StaffEmail));
    }

    [Fact]
    public async Task An_empty_email_is_a_validation_problem()
    {
        using var client = CreateClient();

        var response = await LoginAsync(client, "", TestUsers.Password);

        await ProblemDetailsTests.AssertProblem(response, HttpStatusCode.BadRequest, "VALIDATION_FAILED");
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        Assert.True(json.RootElement.GetProperty("errors").TryGetProperty("email", out _));
    }

    [Fact]
    public async Task A_form_post_is_refused_with_415()
    {
        await CreateStaffAsync();
        using var client = CreateClient();
        using var form = new FormUrlEncodedContent(
            new Dictionary<string, string> { ["email"] = StaffEmail, ["password"] = TestUsers.Password });

        var response = await client.PostAsync(new Uri("/api/auth/login", UriKind.Relative), form, Ct);

        await ProblemDetailsTests.AssertProblem(response, HttpStatusCode.UnsupportedMediaType, "UNSUPPORTED_MEDIA_TYPE");
    }

    [Fact]
    public async Task A_body_without_a_content_type_is_refused_with_415()
    {
        using var client = CreateClient();
        using var body = new ByteArrayContent("{}"u8.ToArray());

        var response = await client.PostAsync(new Uri("/api/auth/login", UriKind.Relative), body, Ct);

        await ProblemDetailsTests.AssertProblem(response, HttpStatusCode.UnsupportedMediaType, "UNSUPPORTED_MEDIA_TYPE");
    }

    [Fact]
    public async Task The_policies_read_the_scope_that_sign_in_puts_in_the_cookie()
    {
        var world = await Api.CreateWorldAsync();
        BranchRef auckland = new(world.Auckland.Id, world.North.Id),
            hamilton = new(world.Hamilton.Id, world.North.Id),
            sydney = new(world.Sydney.Id, world.Australia.Id);

        Assert.True(await AuthorizeAsync(world.Admin, null, Policies.Admin));
        Assert.False(await AuthorizeAsync(world.NorthManager, null, Policies.Admin));

        Assert.True(await AuthorizeAsync(world.NorthManager, auckland, Policies.ManageBranch));
        Assert.False(await AuthorizeAsync(world.NorthManager, sydney, Policies.ManageBranch));
        Assert.True(await AuthorizeAsync(world.NorthManager, new RegionRef(world.North.Id), Policies.ManageRegion));

        Assert.True(await AuthorizeAsync(world.AucklandStaff, auckland, Policies.WorkAtBranch));
        Assert.False(await AuthorizeAsync(world.AucklandStaff, hamilton, Policies.WorkAtBranch));
        Assert.False(await AuthorizeAsync(world.AucklandStaff, auckland, Policies.ManageBranch));
    }

    private async Task<Branch> CreateStaffAsync()
    {
        var region = await Api.CreateRegionAsync("NTH", "North");
        var branch = await Api.CreateBranchAsync(region, "AKL01", "Auckland");
        await Api.CreateUserAsync(StaffEmail, UserRole.Staff, homeBranchId: branch.Id);
        return branch;
    }

    private static Task<HttpResponseMessage> LoginAsync(HttpClient client, string email, string password) =>
        client.PostAsJsonAsync("/api/auth/login", new LoginRequest(email, password), Ct);

    private async Task<DateTimeOffset?> LockoutEndAsync(string email)
    {
        await using var scope = Api.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        return (await users.FindByEmailAsync(email))?.LockoutEnd;
    }

    private async Task<bool> AuthorizeAsync(AppUser user, object? resource, string policy)
    {
        await using var scope = Api.Services.CreateAsyncScope();
        var signIn = scope.ServiceProvider.GetRequiredService<SignInManager<AppUser>>();
        ClaimsPrincipal principal = await signIn.CreateUserPrincipalAsync(user);
        var authorization = scope.ServiceProvider.GetRequiredService<IAuthorizationService>();
        return (await authorization.AuthorizeAsync(principal, resource, policy)).Succeeded;
    }
}
