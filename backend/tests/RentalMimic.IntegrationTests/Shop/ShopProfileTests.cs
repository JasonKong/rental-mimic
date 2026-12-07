using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure.Security;
using RentalMimic.Api.Modules.Auth;
using RentalMimic.Api.Modules.Customers;
using RentalMimic.Api.Modules.Shop;
using RentalMimic.IntegrationTests.Infrastructure;
using static RentalMimic.IntegrationTests.Infrastructure.ProblemDetailsTests;

namespace RentalMimic.IntegrationTests.Shop;

/// <summary>
/// A customer's own account on the storefront (M12): the details, with <c>If-Match</c> on the
/// customer; the password; and closing the account.
/// </summary>
public sealed class ShopProfileTests(ApiFactory api) : ApiTest(api)
{
    private const string Email = "ana@totara-earthworks.example";
    private const string NewPassword = "A-new-password-2027";

    [Fact]
    public async Task The_account_carries_the_customers_version_once_there_is_a_customer()
    {
        var customer = await Api.CreateAccountAsync("Totara Earthworks Ltd", Email, phone: "09 555 0100");
        await Api.CreateCustomerLoginAsync(Email, customer.Id);
        await Api.CreateCustomerLoginAsync("new@example.test");
        using var bound = await Api.SignedInShopClientAsync(Email);
        using var unbound = await Api.SignedInShopClientAsync("new@example.test");

        var response = await bound.GetAsync(Me, Ct);

        Assert.Equal(ETagOf(await CustomerAsync(customer.Id)), response.Headers.ETag?.Tag);
        Assert.Equal(
            new ShopMeResponse(Email, true, "Totara Earthworks Ltd", "09 555 0100", customer.Id),
            await response.Content.ReadFromJsonAsync<ShopMeResponse>(Json, Ct));
        Assert.Null((await unbound.GetAsync(Me, Ct)).Headers.ETag);
    }

    [Fact]
    public async Task Changing_the_details_changes_the_customer_with_if_match()
    {
        var customer = await Api.CreateAccountAsync("Totara Earthworks Ltd", Email, discountPercent: 12.5m, phone: "09 555 0100");
        await Api.CreateCustomerLoginAsync(Email, customer.Id);
        using var client = await Api.SignedInShopClientAsync(Email);
        var etag = (await client.GetAsync(Me, Ct)).Headers.ETag!.Tag;

        var response = await PutMeAsync(client, new { name = " Totara Earthworks Limited ", phone = " " }, etag);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var changed = await CustomerAsync(customer.Id);
        Assert.Equal(
            ("Totara Earthworks Limited", (string?)null, 12.5m, Email, CustomerType.Account),
            (changed.Name, changed.Phone, changed.DiscountPercent, changed.Email, changed.Type));
        Assert.Equal(ETagOf(changed), response.Headers.ETag?.Tag);
        Assert.Equal("Totara Earthworks Limited", (await response.Content.ReadFromJsonAsync<ShopMeResponse>(Json, Ct))!.Name);

        // The version that was read is gone now.
        await AssertProblem(await PutMeAsync(client, new { name = "Again", phone = (string?)null }, etag), HttpStatusCode.PreconditionFailed, "STALE_VERSION");
        await AssertProblem(await PutMeAsync(client, new { name = "Again", phone = (string?)null }, null), HttpStatusCode.PreconditionRequired, "VERSION_REQUIRED");
    }

    [Fact]
    public async Task Details_follow_the_customer_rules_and_need_a_confirmed_email()
    {
        var customer = await Api.CreateAccountAsync("Totara Earthworks Ltd", Email);
        await Api.CreateCustomerLoginAsync(Email, customer.Id);
        await Api.CreateCustomerLoginAsync("new@example.test");
        using var client = await Api.SignedInShopClientAsync(Email);
        using var unconfirmed = await Api.SignedInShopClientAsync("new@example.test");
        var etag = (await client.GetAsync(Me, Ct)).Headers.ETag!.Tag;

        await AssertFieldError(await PutMeAsync(client, new { name = " ", phone = (string?)null }, etag), "name");
        await AssertFieldError(await PutMeAsync(client, new { name = "Ana", phone = "call me" }, etag), "phone");
        await AssertProblem(
            await PutMeAsync(unconfirmed, new { name = "Ana", phone = (string?)null }, "\"AAAAAAAAAAA=\""), HttpStatusCode.Forbidden, "FORBIDDEN");
    }

    [Fact]
    public async Task Changing_the_password_ends_the_other_sessions_and_keeps_this_one()
    {
        var login = await Api.CreateCustomerLoginAsync(Email);
        using var client = await Api.SignedInShopClientAsync(Email);
        using var elsewhere = await Api.SignedInShopClientAsync(Email);

        var response = await client.PutAsJsonAsync("/api/shop/me/password", new { currentPassword = TestUsers.Password, newPassword = NewPassword }, Ct);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Contains(response.Headers.GetValues("Set-Cookie"), c => c.StartsWith(ShopSession.CookieName + "=", StringComparison.Ordinal));
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(Me, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await elsewhere.GetAsync(Me, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await LoginAsync(TestUsers.Password)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(NewPassword)).StatusCode);
        var entry = Assert.Single(await AuditAsync(), e => e.Kind == AuditKind.PasswordChanged);
        Assert.Equal((login.Id, login.Id), (entry.ActorUserId, entry.SubjectUserId));
    }

    [Fact]
    public async Task A_wrong_current_password_or_a_weak_new_one_is_a_field_error_and_changes_nothing()
    {
        await Api.CreateCustomerLoginAsync(Email);
        using var client = await Api.SignedInShopClientAsync(Email);

        await AssertFieldError(
            await client.PutAsJsonAsync("/api/shop/me/password", new { currentPassword = "Wrong-password-1", newPassword = NewPassword }, Ct),
            "currentPassword");
        await AssertFieldError(
            await client.PutAsJsonAsync("/api/shop/me/password", new { currentPassword = TestUsers.Password, newPassword = "short" }, Ct),
            "newPassword");

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(Me, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(TestUsers.Password)).StatusCode);
    }

    [Fact]
    public async Task Closing_the_account_disables_the_login_ends_its_sessions_and_keeps_the_customer()
    {
        var customer = await Api.CreateAccountAsync("Totara Earthworks Ltd", Email);
        var login = await Api.CreateCustomerLoginAsync(Email, customer.Id);
        using var client = await Api.SignedInShopClientAsync(Email);
        using var elsewhere = await Api.SignedInShopClientAsync(Email);

        await AssertFieldError(await CloseAsync(client, "Wrong-password-1"), "password");
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(Me, Ct)).StatusCode);

        var response = await CloseAsync(client, TestUsers.Password);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(Me, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await elsewhere.GetAsync(Me, Ct)).StatusCode);
        await AssertProblem(await LoginAsync(TestUsers.Password), HttpStatusCode.Unauthorized, "INVALID_CREDENTIALS");

        var closed = await Api.QueryAsync(db => db.Users.AsNoTracking().SingleAsync(u => u.Id == login.Id, Ct));
        Assert.Equal((false, Api.Time.GetUtcNow(), (int?)customer.Id), (closed.IsActive, closed.ClosedAt, closed.CustomerId));
        Assert.True((await CustomerAsync(customer.Id)).IsActive);
        var entry = Assert.Single(await AuditAsync(), e => e.Kind == AuditKind.CustomerClosed);
        Assert.Equal((login.Id, login.Id), (entry.ActorUserId, entry.SubjectUserId));
    }

    [Fact]
    public async Task A_closed_account_does_not_open_again_from_the_storefront()
    {
        var login = await Api.CreateCustomerLoginAsync(Email, (await Api.CreateAccountAsync("Totara Earthworks Ltd", Email)).Id);
        using var client = await Api.SignedInShopClientAsync(Email);
        Assert.Equal(HttpStatusCode.NoContent, (await CloseAsync(client, TestUsers.Password)).StatusCode);

        Assert.Equal(HttpStatusCode.Accepted, (await client.PostAsJsonAsync("/api/shop/auth/forgot", new { email = Email }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, (await client.PostAsJsonAsync("/api/shop/auth/confirm/resend", new { email = Email }, Ct)).StatusCode);
        Assert.Empty(await Api.EmailsAsync());

        Assert.Equal(HttpStatusCode.Accepted, (await client.PostAsJsonAsync(
            "/api/shop/auth/register", new { name = "Ana", email = Email, phone = (string?)null, password = NewPassword }, Ct)).StatusCode);

        var email = Assert.Single(await Api.EmailsAsync());
        Assert.Equal((Email, ShopEmails.Purposes.AccountClosed), (email.To, email.Purpose));
        Assert.Single(await Api.QueryAsync(db => db.Users.Where(u => u.Email == Email).ToListAsync(Ct)));
        Assert.False((await Api.QueryAsync(db => db.Users.AsNoTracking().SingleAsync(u => u.Id == login.Id, Ct))).IsActive);
    }

    private static readonly Uri Me = new("/api/shop/me", UriKind.Relative);

    private static Task<HttpResponseMessage> PutMeAsync(HttpClient client, object body, string? etag)
    {
        var request = new HttpRequestMessage(HttpMethod.Put, Me) { Content = JsonContent.Create(body) };
        if (etag is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", etag);
        }

        return client.SendAsync(request, Ct);
    }

    private static Task<HttpResponseMessage> CloseAsync(HttpClient client, string password) =>
        client.PostAsJsonAsync("/api/shop/me/close", new { password }, Ct);

    private Task<HttpResponseMessage> LoginAsync(string password) =>
        Api.CreateShopClient().PostAsJsonAsync("/api/shop/auth/login", new { email = Email, password }, Ct);

    private Task<Customer> CustomerAsync(int id) => Api.QueryAsync(db => db.Set<Customer>().AsNoTracking().SingleAsync(c => c.Id == id, Ct));

    private Task<List<AuditEntry>> AuditAsync() => Api.QueryAsync(db => db.Set<AuditEntry>().AsNoTracking().OrderBy(e => e.Id).ToListAsync(Ct));

    private static string ETagOf(Customer customer) => $"\"{Convert.ToBase64String(customer.RowVersion)}\"";
}
