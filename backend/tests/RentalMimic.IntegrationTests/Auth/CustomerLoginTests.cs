using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Infrastructure.Http;
using RentalMimic.Api.Infrastructure.Security;
using RentalMimic.Api.Modules.Auth;
using RentalMimic.IntegrationTests.Infrastructure;
using static RentalMimic.IntegrationTests.Infrastructure.ProblemDetailsTests;

namespace RentalMimic.IntegrationTests.Auth;

/// <summary>
/// Customer logins (M12) share Identity's users table with staff, and nothing for staff lets them
/// in or shows them: staff sign-in, the staff policies and the user screens.
/// </summary>
public sealed class CustomerLoginTests(ApiFactory api) : ApiTest(api)
{
    private const string CustomerEmail = "buyer@example.test";

    [Fact]
    public async Task Staff_sign_in_answers_a_customer_login_like_a_wrong_password_and_records_a_failure()
    {
        await Api.CreateWorldAsync();
        var customer = await Api.CreateAccountAsync("Buyer Ltd", CustomerEmail);
        await Api.CreateCustomerLoginAsync(CustomerEmail, customer.Id);
        using var client = CreateClient();

        var asCustomer = await client.PostAsJsonAsync("/api/auth/login", new { email = CustomerEmail, password = TestUsers.Password }, Ct);
        var wrongPassword = await client.PostAsJsonAsync(
            "/api/auth/login", new { email = TestData.AucklandStaffEmail, password = "Wrong-password-1" }, Ct);

        await AssertProblem(asCustomer, HttpStatusCode.Unauthorized, AuthEndpoints.InvalidCredentials);
        Assert.False(asCustomer.Headers.Contains("Set-Cookie"));
        Assert.Equal(await WithoutTraceAsync(wrongPassword), await WithoutTraceAsync(asCustomer));
        var failure = await Api.QueryAsync(d => d.Set<AuditEntry>().OrderBy(e => e.Id).FirstAsync(Ct));
        Assert.Equal((AuditKind.SignInFailed, (int?)null, CustomerEmail), (failure.Kind, failure.SubjectUserId, failure.Email));
    }

    [Fact]
    public async Task The_users_list_and_the_user_screens_leave_customer_logins_out()
    {
        await Api.CreateWorldAsync();
        var login = await Api.CreateCustomerLoginAsync(CustomerEmail);
        using var admin = await SignedInClientAsync(TestData.AdminEmail);

        var all = await (await admin.SendJsonAsync(HttpMethod.Get, "/api/users")).ReadOkJsonAsync<PagedResult<UserSummary>>();
        var search = await (await admin.SendJsonAsync(HttpMethod.Get, "/api/users?q=buyer")).ReadOkJsonAsync<PagedResult<UserSummary>>();

        Assert.Equal(4, all.Total);
        Assert.DoesNotContain(all.Items, u => u.Id == login.Id);
        Assert.Empty(search.Items);
        foreach (var (method, path, body) in new (HttpMethod, string, object?)[]
                 {
                     (HttpMethod.Get, "", null),
                     (HttpMethod.Put, "", new { displayName = "Buyer", role = "Admin" }),
                     (HttpMethod.Post, "/disable", null),
                     (HttpMethod.Post, "/enable", null),
                     (HttpMethod.Post, "/password", new { password = "Another-password-2" }),
                     (HttpMethod.Delete, "/two-factor", null),
                 })
        {
            var response = await admin.SendJsonAsync(method, $"/api/users/{login.Id}{path}", body);
            await AssertProblem(response, HttpStatusCode.NotFound, "NOT_FOUND");
        }
    }

    [Fact]
    public async Task Staff_endpoints_need_the_staff_cookie_and_one_of_the_staff_roles()
    {
        await using var scope = Api.Services.CreateAsyncScope();
        var policies = scope.ServiceProvider.GetRequiredService<IAuthorizationPolicyProvider>();

        foreach (var policy in new[] { await policies.GetFallbackPolicyAsync(), await policies.GetDefaultPolicyAsync() })
        {
            Assert.NotNull(policy);
            Assert.Equal([IdentityConstants.ApplicationScheme], policy.AuthenticationSchemes);
            var roles = Assert.Single(policy.Requirements.OfType<RolesAuthorizationRequirement>());
            Assert.Equal(["Admin", "RegionManager", "Staff"], roles.AllowedRoles.Order());
        }
    }

    [Fact]
    public async Task A_signed_in_user_without_a_staff_role_is_forbidden()
    {
        await Api.CreateWorldAsync();
        var login = await Api.CreateCustomerLoginAsync(CustomerEmail);
        await using var scope = Api.Services.CreateAsyncScope();
        var signIn = scope.ServiceProvider.GetRequiredService<SignInManager<AppUser>>();
        var principal = await signIn.CreateUserPrincipalAsync(login);
        var authorization = scope.ServiceProvider.GetRequiredService<IAuthorizationService>();
        var fallback = await scope.ServiceProvider.GetRequiredService<IAuthorizationPolicyProvider>().GetFallbackPolicyAsync();

        var result = await authorization.AuthorizeAsync(principal, resource: null, fallback!);

        Assert.True(principal.Identity?.IsAuthenticated);
        Assert.False(result.Succeeded);
    }

    [Fact]
    public async Task Only_a_customer_login_has_a_customer_and_a_customer_has_at_most_one_login()
    {
        var world = await Api.CreateWorldAsync();
        var customer = await Api.CreateAccountAsync("Buyer Ltd", CustomerEmail);
        var other = await Api.CreateAccountAsync("Other Ltd", "other@example.test");
        await Api.CreateCustomerLoginAsync(CustomerEmail, customer.Id);

        var staffWithCustomer = await SetCustomerAsync(world.AucklandStaff.Id, other.Id);
        var secondLogin = await Record.ExceptionAsync(() => Api.CreateCustomerLoginAsync("second@example.test", customer.Id));

        Assert.Contains("CK_Users_CustomerLogin", staffWithCustomer.InnerException?.Message, StringComparison.Ordinal);
        Assert.Contains("IX_Users_CustomerId", secondLogin?.InnerException?.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_email_belongs_to_one_user_of_either_kind()
    {
        await Api.CreateWorldAsync();

        var taken = await Record.ExceptionAsync(() => Api.CreateCustomerLoginAsync(TestData.AucklandStaffEmail.ToUpperInvariant()));

        Assert.NotNull(taken);
        Assert.Contains("is already taken", taken.Message, StringComparison.Ordinal);
    }

    private async Task<DbUpdateException> SetCustomerAsync(int userId, int customerId)
    {
        await using var scope = Api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var user = await db.Users.SingleAsync(u => u.Id == userId, Ct);
        user.CustomerId = customerId;
        return await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync(Ct));
    }

    /// <summary>The problem's members other than its trace id, which differs for every request.</summary>
    private static async Task<string> WithoutTraceAsync(HttpResponseMessage response)
    {
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        return string.Join("; ", json.RootElement.EnumerateObject().Where(p => p.Name != "traceId").Select(p => $"{p.Name}={p.Value}"));
    }
}
