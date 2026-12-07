using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Modules.Auth;
using RentalMimic.Api.Modules.Customers;
using RentalMimic.IntegrationTests.Infrastructure;
using static RentalMimic.IntegrationTests.Infrastructure.ProblemDetailsTests;

namespace RentalMimic.IntegrationTests.Customers;

/// <summary>
/// A customer's online login (M12) in the back office: shown on the customer, locked and unlocked
/// by admins and region managers. Who may do it is in <see cref="CustomerAuthorizationTests"/>.
/// </summary>
public sealed class CustomerOnlineLoginTests(ApiFactory api) : ApiTest(api)
{
    private const string Email = "ana@totara-earthworks.example";

    [Fact]
    public async Task A_customer_shows_its_online_login_or_none()
    {
        await Api.CreateWorldAsync();
        var withLogin = await Api.CreateAccountAsync("Totara Earthworks Ltd", Email);
        var without = await Api.CreateAccountAsync("Harbour Builders", "accounts@harbour.example");
        await Api.CreateCustomerLoginAsync(Email, withLogin.Id);
        // A login whose email is not confirmed is linked to no customer, even with the same address.
        await Api.CreateCustomerLoginAsync("accounts@harbour.example");
        using var admin = await SignedInClientAsync(TestData.AdminEmail);

        Assert.Equal(
            new CustomerOnlineLogin(Email, CustomerLoginStatus.Active),
            (await GetAsync(admin, withLogin.Id)).OnlineLogin);
        Assert.Null((await GetAsync(admin, without.Id)).OnlineLogin);
    }

    [Fact]
    public async Task A_lock_ends_the_logins_sessions_and_sign_in_until_it_is_unlocked()
    {
        await Api.CreateWorldAsync();
        var customer = await Api.CreateAccountAsync("Totara Earthworks Ltd", Email);
        var login = await Api.CreateCustomerLoginAsync(Email, customer.Id);
        using var shop = await Api.SignedInShopClientAsync(Email);
        using var manager = await SignedInClientAsync(TestData.NorthManagerEmail);

        var locked = await manager.SendJsonAsync(HttpMethod.Post, $"/api/customers/{customer.Id}/login/lock");

        Assert.Equal(HttpStatusCode.OK, locked.StatusCode);
        Assert.Equal(CustomerLoginStatus.Locked, (await ReadAsync(locked)).OnlineLogin?.Status);
        Assert.Equal(HttpTestExtensions.ETagOf(customer.RowVersion), locked.Headers.ETag?.Tag);
        Assert.Equal(HttpStatusCode.Unauthorized, (await shop.GetAsync(Me, Ct)).StatusCode);
        await AssertProblem(await ShopLoginAsync(), HttpStatusCode.Unauthorized, "INVALID_CREDENTIALS");
        var user = await Api.QueryAsync(db => db.Users.AsNoTracking().SingleAsync(u => u.Id == login.Id, Ct));
        Assert.Equal((false, (DateTimeOffset?)null), (user.IsActive, user.ClosedAt));

        // A second lock changes nothing and records nothing.
        Assert.Equal(HttpStatusCode.OK, (await manager.SendJsonAsync(HttpMethod.Post, $"/api/customers/{customer.Id}/login/lock")).StatusCode);
        var entry = Assert.Single(await AuditAsync(), e => e.Kind == AuditKind.CustomerLocked);
        Assert.Equal(login.Id, entry.SubjectUserId);
        Assert.Equal($"Locked the online login of {customer.Code}.", entry.Details);

        var unlocked = await manager.SendJsonAsync(HttpMethod.Post, $"/api/customers/{customer.Id}/login/unlock");

        Assert.Equal(CustomerLoginStatus.Active, (await ReadAsync(unlocked)).OnlineLogin?.Status);
        Assert.Equal(HttpStatusCode.OK, (await ShopLoginAsync()).StatusCode);
        Assert.Single(await AuditAsync(), e => e.Kind == AuditKind.CustomerUnlocked);
    }

    [Fact]
    public async Task Unlocking_opens_an_account_its_customer_closed_and_lifts_a_lockout()
    {
        await Api.CreateWorldAsync();
        var customer = await Api.CreateAccountAsync("Totara Earthworks Ltd", Email);
        var login = await Api.CreateCustomerLoginAsync(Email, customer.Id);
        using (var shop = await Api.SignedInShopClientAsync(Email))
        {
            Assert.Equal(HttpStatusCode.NoContent, (await shop.PostAsJsonAsync("/api/shop/me/close", new { password = TestUsers.Password }, Ct)).StatusCode);
        }

        await Api.QueryAsync(db => db.Users.Where(u => u.Id == login.Id)
            .ExecuteUpdateAsync(u => u.SetProperty(x => x.LockoutEnd, DateTimeOffset.UtcNow.AddMinutes(5)).SetProperty(x => x.AccessFailedCount, 5), Ct));
        using var admin = await SignedInClientAsync(TestData.AdminEmail);
        Assert.Equal(CustomerLoginStatus.Closed, (await GetAsync(admin, customer.Id)).OnlineLogin?.Status);

        var response = await admin.SendJsonAsync(HttpMethod.Post, $"/api/customers/{customer.Id}/login/unlock");

        Assert.Equal(CustomerLoginStatus.Active, (await ReadAsync(response)).OnlineLogin?.Status);
        var user = await Api.QueryAsync(db => db.Users.AsNoTracking().SingleAsync(u => u.Id == login.Id, Ct));
        Assert.Equal((true, (DateTimeOffset?)null, (DateTimeOffset?)null, 0), (user.IsActive, user.ClosedAt, user.LockoutEnd, user.AccessFailedCount));
        Assert.Equal(HttpStatusCode.OK, (await ShopLoginAsync()).StatusCode);
        var entry = Assert.Single(await AuditAsync(), e => e.Kind == AuditKind.CustomerUnlocked);
        Assert.Equal($"Opened the closed online login of {customer.Code} again.", entry.Details);

        // An active login stays as it is.
        Assert.Equal(HttpStatusCode.OK, (await admin.SendJsonAsync(HttpMethod.Post, $"/api/customers/{customer.Id}/login/unlock")).StatusCode);
        Assert.Single(await AuditAsync(), e => e.Kind == AuditKind.CustomerUnlocked);
    }

    [Fact]
    public async Task A_customer_without_a_login_or_no_customer_is_not_found()
    {
        await Api.CreateWorldAsync();
        var customer = await Api.CreateAccountAsync("Harbour Builders", "accounts@harbour.example");
        using var admin = await SignedInClientAsync(TestData.AdminEmail);

        await AssertProblem(
            await admin.SendJsonAsync(HttpMethod.Post, $"/api/customers/{customer.Id}/login/lock"), HttpStatusCode.NotFound, "NOT_FOUND");
        await AssertProblem(
            await admin.SendJsonAsync(HttpMethod.Post, "/api/customers/999999/login/unlock"), HttpStatusCode.NotFound, "NOT_FOUND");
        Assert.Empty(await AuditAsync());
    }

    private static readonly Uri Me = new("/api/shop/me", UriKind.Relative);

    private static async Task<CustomerResponse> GetAsync(HttpClient client, int id) =>
        await ReadAsync(await client.SendJsonAsync(HttpMethod.Get, $"/api/customers/{id}"));

    private static async Task<CustomerResponse> ReadAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<CustomerResponse>(Json, Ct))!;
    }

    private Task<HttpResponseMessage> ShopLoginAsync() =>
        Api.CreateShopClient().PostAsJsonAsync("/api/shop/auth/login", new { email = Email, password = TestUsers.Password }, Ct);

    private Task<List<AuditEntry>> AuditAsync() =>
        Api.QueryAsync(db => db.Set<AuditEntry>().AsNoTracking().Where(e => e.Kind == AuditKind.CustomerLocked || e.Kind == AuditKind.CustomerUnlocked).OrderBy(e => e.Id).ToListAsync(Ct));
}
