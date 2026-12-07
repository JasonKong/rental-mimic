using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure.Email;
using RentalMimic.Api.Infrastructure.Security;
using RentalMimic.Api.Modules.Auth;
using RentalMimic.Api.Modules.Customers;
using RentalMimic.Api.Modules.Shop;
using RentalMimic.IntegrationTests.Infrastructure;
using static RentalMimic.IntegrationTests.Infrastructure.ProblemDetailsTests;

namespace RentalMimic.IntegrationTests.Shop;

/// <summary>
/// Confirming a customer login's email (M12): the link from the email works once and for 3 days,
/// binds the login to the customer staff made for the address or makes one, and signs in.
/// </summary>
public sealed class ShopConfirmationTests(ApiFactory api) : ApiTest(api)
{
    private const string Email = "ana@totara-earthworks.example";

    [Fact]
    public async Task Confirming_makes_a_new_account_customer_from_the_registration_and_signs_in()
    {
        using var client = Api.CreateShopClient();
        var (id, token) = await RegisterAsync(client, "Ana Tane", Email, "021 555 0199");

        var response = await ConfirmAsync(client, id, token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var me = await response.Content.ReadFromJsonAsync<ShopMeResponse>(Json, Ct);
        var customer = await Api.QueryAsync(db => db.Set<Customer>().AsNoTracking().SingleAsync(Ct));
        Assert.Equal(new ShopMeResponse(Email, true, "Ana Tane", "021 555 0199", customer.Id), me);
        Assert.Equal(
            ("Ana Tane", CustomerType.Account, Email, "021 555 0199", 0m, true),
            (customer.Name, customer.Type, customer.Email, customer.Phone, customer.DiscountPercent, customer.IsActive));
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(new Uri("/api/shop/me", UriKind.Relative), Ct)).StatusCode);

        var login = await LoginAsync(id);
        Assert.Equal((true, (int?)customer.Id), (login.EmailConfirmed, login.CustomerId));
        var entry = (await AuditAsync())[^1];
        Assert.Equal(
            (AuditKind.CustomerEmailConfirmed, id, id, $"Confirmed the email on the storefront; made the new customer {customer.Code}."),
            (entry.Kind, entry.ActorUserId, entry.SubjectUserId, entry.Details));
    }

    [Fact]
    public async Task Confirming_binds_the_account_customer_staff_made_for_the_address_and_keeps_its_discount()
    {
        var staffs = await Api.CreateAccountAsync("Totara Earthworks Ltd", Email.ToUpperInvariant(), discountPercent: 12.5m, phone: "09 555 0100");
        using var client = Api.CreateShopClient();
        var (id, token) = await RegisterAsync(client, "Ana Tane", Email, "021 555 0199");

        var me = await (await ConfirmAsync(client, id, token)).Content.ReadFromJsonAsync<ShopMeResponse>(Json, Ct);

        // The customer's own name and phone, not those given at registration.
        Assert.Equal(new ShopMeResponse(Email, true, "Totara Earthworks Ltd", "09 555 0100", staffs.Id), me);
        var customer = Assert.Single(await Api.QueryAsync(db => db.Set<Customer>().AsNoTracking().ToListAsync(Ct)));
        Assert.Equal((staffs.Id, 12.5m), (customer.Id, customer.DiscountPercent));
        Assert.Equal(
            $"Confirmed the email on the storefront; bound to {customer.Code} Totara Earthworks Ltd, which staff made.",
            (await AuditAsync())[^1].Details);
    }

    [Fact]
    public async Task Only_an_active_account_customer_without_a_login_is_bound_and_the_oldest_of_several()
    {
        await Api.CreateAccountAsync("Closed Ltd", Email, discountPercent: 5, isActive: false);
        await Api.SaveAsync(new Customer { Name = "Walk-in Ltd", Type = CustomerType.WalkIn, Phone = "021 555 0100", Email = Email });
        var taken = await Api.CreateAccountAsync("Taken Ltd", Email, discountPercent: 7);
        await Api.CreateCustomerLoginAsync("someone@example.test", taken.Id);
        var oldest = await Api.CreateAccountAsync("Oldest Ltd", Email, discountPercent: 10);
        await Api.CreateAccountAsync("Newer Ltd", Email, discountPercent: 20);
        using var client = Api.CreateShopClient();
        var (id, token) = await RegisterAsync(client, "Ana Tane", Email);

        var me = await (await ConfirmAsync(client, id, token)).Content.ReadFromJsonAsync<ShopMeResponse>(Json, Ct);

        Assert.Equal(oldest.Id, me!.CustomerId);
        Assert.Equal("Oldest Ltd", me.Name);
    }

    [Fact]
    public async Task A_link_works_once_and_a_second_email_ends_with_the_first_use()
    {
        using var client = Api.CreateShopClient();
        var (id, first) = await RegisterAsync(client, "Ana Tane", Email);
        Assert.Equal(HttpStatusCode.Accepted, (await ResendAsync(client, Email)).StatusCode);
        var emails = await Api.EmailsAsync();
        Assert.Equal(2, emails.Count);
        var second = Token(emails[1]);

        Assert.Equal(HttpStatusCode.OK, (await ConfirmAsync(Api.CreateShopClient(), id, second)).StatusCode);

        await AssertProblem(await ConfirmAsync(client, id, second), HttpStatusCode.BadRequest, ShopConfirmation.TokenInvalid);
        await AssertProblem(await ConfirmAsync(client, id, first), HttpStatusCode.BadRequest, ShopConfirmation.TokenInvalid);
        Assert.Single(await Api.QueryAsync(db => db.Set<Customer>().ToListAsync(Ct)));
    }

    [Fact]
    public async Task Confirming_renews_the_security_stamp_so_other_sessions_of_the_login_end()
    {
        using var client = Api.CreateShopClient();
        var (id, token) = await RegisterAsync(client, "Ana Tane", Email);
        // A login whose email is not confirmed yet can sign in.
        using var elsewhere = await Api.SignedInShopClientAsync(Email);
        Assert.Equal(HttpStatusCode.OK, (await elsewhere.GetAsync(new Uri("/api/shop/me", UriKind.Relative), Ct)).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await ConfirmAsync(client, id, token)).StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, (await elsewhere.GetAsync(new Uri("/api/shop/me", UriKind.Relative), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(new Uri("/api/shop/me", UriKind.Relative), Ct)).StatusCode);
    }

    [Fact]
    public async Task A_link_lasts_3_days()
    {
        using var client = Api.CreateShopClient();
        var (id, token) = await RegisterAsync(client, "Ana Tane", Email);

        Api.Time.Advance(TimeSpan.FromDays(3).Add(TimeSpan.FromSeconds(1)));

        await AssertProblem(await ConfirmAsync(client, id, token), HttpStatusCode.BadRequest, ShopConfirmation.TokenInvalid);
        Assert.False((await LoginAsync(id)).EmailConfirmed);
        Assert.Empty(await Api.QueryAsync(db => db.Set<Customer>().ToListAsync(Ct)));
        Assert.DoesNotContain(await AuditAsync(), e => e.Kind == AuditKind.CustomerEmailConfirmed);
    }

    [Fact]
    public async Task A_wrong_link_gets_the_same_answer_whatever_is_wrong_and_no_session()
    {
        var staff = await Api.CreateUserAsync("mere@mimic-hire.example", UserRole.Staff);
        using var client = Api.CreateShopClient();
        var (id, token) = await RegisterAsync(client, "Ana Tane", Email);
        var (otherId, _) = await RegisterAsync(client, "Mere", "mere@example.test");

        var answers = new List<string>();
        foreach (var (loginId, linkToken) in new[]
        {
            (id, token[..^3] + "AAA"),
            (id, "not-a-token"),
            (otherId, token),
            (id + 1000, token),
            (staff.Id, token),
        })
        {
            var response = await ConfirmAsync(client, loginId, linkToken);
            await AssertProblem(response, HttpStatusCode.BadRequest, ShopConfirmation.TokenInvalid);
            Assert.False(response.Headers.Contains("Set-Cookie"));
            answers.Add(WithoutTraceId(await response.Content.ReadAsStringAsync(Ct)));
        }

        Assert.All(answers, answer => Assert.Equal(answers[0], answer));
        Assert.False((await LoginAsync(id)).EmailConfirmed);
    }

    [Fact]
    public async Task Resending_sends_only_to_an_unconfirmed_customer_login_and_answers_the_same_202()
    {
        await Api.CreateUserAsync("staff@mimic-hire.example", UserRole.Staff);
        await Api.CreateCustomerLoginAsync("confirmed@example.test", (await Api.CreateAccountAsync("Confirmed Ltd", "confirmed@example.test")).Id);
        var unconfirmed = await Api.CreateCustomerLoginAsync("unconfirmed@example.test");
        using var client = Api.CreateShopClient();

        var answers = new List<string>();
        foreach (var email in new[] { "unconfirmed@example.test", "confirmed@example.test", "staff@mimic-hire.example", "nobody@example.test" })
        {
            var response = await ResendAsync(client, email);
            answers.Add($"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync(Ct)}");
        }

        Assert.All(answers, answer => Assert.Equal("202 ", answer));
        var sent = Assert.Single(await Api.EmailsAsync());
        Assert.Equal(("unconfirmed@example.test", ShopEmails.Purposes.ConfirmEmail), (sent.To, sent.Purpose));
        Assert.Equal(unconfirmed.Id.ToString(CultureInfo.InvariantCulture), EmailTestData.QueryValue(EmailTestData.LinkIn(sent), "id"));
    }

    private async Task<(int Id, string Token)> RegisterAsync(HttpClient client, string name, string email, string? phone = null)
    {
        var before = (await Api.EmailsAsync()).Count;
        var response = await client.PostAsJsonAsync(
            "/api/shop/auth/register", new { name, email, phone, password = TestUsers.Password }, Ct);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var link = EmailTestData.LinkIn((await Api.EmailsAsync())[before]);
        return (int.Parse(EmailTestData.QueryValue(link, "id"), CultureInfo.InvariantCulture), EmailTestData.QueryValue(link, "token"));
    }

    private static string Token(EmailMessage email) => EmailTestData.QueryValue(EmailTestData.LinkIn(email), "token");

    private static Task<HttpResponseMessage> ConfirmAsync(HttpClient client, int id, string token) =>
        client.PostAsJsonAsync("/api/shop/auth/confirm", new { id, token }, Ct);

    private static Task<HttpResponseMessage> ResendAsync(HttpClient client, string email) =>
        client.PostAsJsonAsync("/api/shop/auth/confirm/resend", new { email }, Ct);

    private Task<AppUser> LoginAsync(int id) => Api.QueryAsync(db => db.Users.AsNoTracking().SingleAsync(u => u.Id == id, Ct));

    private Task<List<AuditEntry>> AuditAsync() => Api.QueryAsync(db => db.Set<AuditEntry>().AsNoTracking().OrderBy(e => e.Id).ToListAsync(Ct));

    private static string WithoutTraceId(string json)
    {
        var node = System.Text.Json.Nodes.JsonNode.Parse(json)!.AsObject();
        node.Remove("traceId");
        return node.ToJsonString();
    }
}
