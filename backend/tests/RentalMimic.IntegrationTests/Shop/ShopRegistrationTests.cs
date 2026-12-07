using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RentalMimic.Api.Infrastructure.Security;
using RentalMimic.Api.Modules.Auth;
using RentalMimic.Api.Modules.Shop;
using RentalMimic.IntegrationTests.Infrastructure;
using static RentalMimic.IntegrationTests.Infrastructure.ProblemDetailsTests;

namespace RentalMimic.IntegrationTests.Shop;

/// <summary>
/// Registration on the storefront (M12): the same 202 for every address, with what happens next
/// told by email to the address's owner, and never a session.
/// </summary>
public sealed class ShopRegistrationTests(ApiFactory api) : ApiTest(api)
{
    private const string Email = "ana@totara-earthworks.example";
    private const string NewPassword = "Registered-password-1";

    [Fact]
    public async Task A_new_address_gets_an_unconfirmed_login_and_a_confirmation_email_but_no_session()
    {
        using var client = Api.CreateShopClient();

        var response = await RegisterAsync(client, "  Ana Tane ", $" {Email} ", " 021 555 0199 ");

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.False(response.Headers.Contains("Set-Cookie"));
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(new Uri("/api/shop/me", UriKind.Relative), Ct)).StatusCode);

        var login = await LoginAsync(Email);
        Assert.Equal(
            (UserKind.Customer, Email, "Ana Tane", "021 555 0199", false, (int?)null, true),
            (login.Kind, login.Email, login.DisplayName, login.PhoneNumber, login.EmailConfirmed, login.CustomerId, login.IsActive));
        Assert.Empty(await Api.QueryAsync(db => db.UserRoles.Where(r => r.UserId == login.Id).ToListAsync(Ct)));

        var email = Assert.Single(await Api.EmailsAsync());
        Assert.Equal((Email, ShopEmails.Purposes.ConfirmEmail, "Confirm your email for Mimic Hire"), (email.To, email.Purpose, email.Subject));
        Assert.StartsWith("Kia ora Ana Tane,", email.TextBody, StringComparison.Ordinal);
        var link = EmailTestData.LinkIn(email);
        Assert.Equal("http://localhost:5190/account/confirm", link.GetLeftPart(UriPartial.Path));
        Assert.Equal(login.Id.ToString(CultureInfo.InvariantCulture), EmailTestData.QueryValue(link, "id"));
        Assert.True(await IsConfirmTokenAsync(login.Id, EmailTestData.QueryValue(link, "token")));

        var entry = Assert.Single(await Api.QueryAsync(db => db.Set<AuditEntry>().ToListAsync(Ct)));
        Assert.Equal(
            (AuditKind.CustomerRegistered, login.Id, login.Id, Email),
            (entry.Kind, entry.ActorUserId, entry.SubjectUserId, entry.Email));
    }

    [Fact]
    public async Task An_unconfirmed_address_gets_the_confirmation_email_again_and_keeps_its_name_and_password()
    {
        using var client = Api.CreateShopClient();
        Assert.Equal(HttpStatusCode.Accepted, (await RegisterAsync(client, "Ana Tane", Email)).StatusCode);
        var first = await LoginAsync(Email);

        var response = await RegisterAsync(client, "Someone Else", Email.ToUpperInvariant(), password: "Another-password-2");

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var login = await LoginAsync(Email);
        Assert.Equal((first.Id, "Ana Tane", first.PasswordHash), (login.Id, login.DisplayName, login.PasswordHash));
        var emails = await Api.EmailsAsync();
        Assert.Equal([ShopEmails.Purposes.ConfirmEmail, ShopEmails.Purposes.ConfirmEmail], emails.Select(e => e.Purpose));
        Assert.All(emails, e => Assert.Equal(Email, e.To));
        Assert.StartsWith("Kia ora Ana Tane,", emails[1].TextBody, StringComparison.Ordinal);
        Assert.True(await IsConfirmTokenAsync(login.Id, EmailTestData.QueryValue(EmailTestData.LinkIn(emails[1]), "token")));

        var again = (await Api.QueryAsync(db => db.Set<AuditEntry>().OrderBy(e => e.Id).ToListAsync(Ct)))[^1];
        Assert.Equal((AuditKind.CustomerRegistered, (int?)null, login.Id), (again.Kind, again.ActorUserId, again.SubjectUserId));
    }

    [Fact]
    public async Task A_confirmed_customers_address_gets_an_email_that_the_account_exists()
    {
        var customer = await Api.CreateAccountAsync("Totara Earthworks Ltd", Email);
        var existing = await Api.CreateCustomerLoginAsync(Email, customer.Id);
        using var client = Api.CreateShopClient();

        var response = await RegisterAsync(client, "Ana Tane", Email);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var login = await LoginAsync(Email);
        Assert.Equal((existing.Id, existing.PasswordHash, existing.SecurityStamp), (login.Id, login.PasswordHash, login.SecurityStamp));
        var email = Assert.Single(await Api.EmailsAsync());
        Assert.Equal((Email, ShopEmails.Purposes.AccountExists), (email.To, email.Purpose));
        Assert.Equal("http://localhost:5190/account/forgot", EmailTestData.LinkIn(email).ToString());
    }

    [Fact]
    public async Task A_staff_address_gets_an_email_that_it_cannot_be_used_and_the_staff_user_is_untouched()
    {
        var staff = await Api.CreateUserAsync("mere@mimic-hire.example", UserRole.Staff);
        using var client = Api.CreateShopClient();

        var response = await RegisterAsync(client, "Mere", "mere@mimic-hire.example");

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var login = await LoginAsync("mere@mimic-hire.example");
        Assert.Equal(
            (staff.Id, UserKind.Staff, staff.PasswordHash, staff.SecurityStamp, false),
            (login.Id, login.Kind, login.PasswordHash, login.SecurityStamp, login.EmailConfirmed));
        var email = Assert.Single(await Api.EmailsAsync());
        Assert.Equal(("mere@mimic-hire.example", ShopEmails.Purposes.StaffAddress), (email.To, email.Purpose));
        Assert.DoesNotContain("http", email.TextBody, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Every_answer_is_the_same_whether_or_not_the_address_has_an_account()
    {
        await Api.CreateUserAsync("staff@mimic-hire.example", UserRole.Staff);
        await Api.CreateCustomerLoginAsync("confirmed@example.test", (await Api.CreateAccountAsync("Confirmed Ltd", "confirmed@example.test")).Id);
        await Api.CreateCustomerLoginAsync("unconfirmed@example.test");
        var closed = await Api.CreateCustomerLoginAsync("closed@example.test");
        await Api.QueryAsync(db => db.Users.Where(u => u.Id == closed.Id).ExecuteUpdateAsync(s => s.SetProperty(u => u.IsActive, false), Ct));
        using var client = Api.CreateShopClient();

        var answers = new List<string>();
        foreach (var email in new[] { "new@example.test", "unconfirmed@example.test", "confirmed@example.test", "staff@mimic-hire.example", "closed@example.test" })
        {
            var response = await RegisterAsync(client, "Someone", email);
            var headers = response.Headers.Concat(response.Content.Headers)
                .Where(h => h.Key is not "Date" and not "traceparent")
                .Select(h => $"{h.Key}: {string.Join(",", h.Value)}")
                .Order(StringComparer.Ordinal);
            answers.Add($"{(int)response.StatusCode} [{string.Join("; ", headers)}] {await response.Content.ReadAsStringAsync(Ct)}");
        }

        Assert.Equal(HttpStatusCode.Accepted.ToString("D"), answers[0][..3]);
        Assert.All(answers, answer => Assert.Equal(answers[0], answer));
        Assert.Equal(
            [ShopEmails.Purposes.ConfirmEmail, ShopEmails.Purposes.ConfirmEmail, ShopEmails.Purposes.AccountExists, ShopEmails.Purposes.StaffAddress, ShopEmails.Purposes.AccountClosed],
            (await Api.EmailsAsync()).Select(e => e.Purpose));
    }

    [Theory]
    [InlineData("short1")]
    [InlineData("nodigitsinthis")]
    [InlineData("NOLOWERCASE123")]
    public async Task A_weak_password_is_refused_for_every_address_alike_and_sends_nothing(string password)
    {
        await Api.CreateUserAsync("staff@mimic-hire.example", UserRole.Staff);
        using var client = Api.CreateShopClient();

        var unused = await RegisterAsync(client, "Someone", "new@example.test", password: password);
        var staff = await RegisterAsync(client, "Someone", "staff@mimic-hire.example", password: password);

        await AssertFieldError(unused, "password");
        Assert.Equal(
            Without(await unused.Content.ReadAsStringAsync(Ct), "traceId"),
            Without(await staff.Content.ReadAsStringAsync(Ct), "traceId"));
        Assert.Empty(await Api.EmailsAsync());
        Assert.Null(await Api.QueryAsync(db => db.Users.SingleOrDefaultAsync(u => u.Email == "new@example.test", Ct)));
    }

    [Theory]
    [InlineData("", Email, null, "name")]
    [InlineData("Ana", "", null, "email")]
    [InlineData("Ana", "not-an-email", null, "email")]
    [InlineData("Ana", Email, "call me", "phone")]
    public async Task The_fields_follow_the_customer_rules(string name, string email, string? phone, string field)
    {
        using var client = Api.CreateShopClient();

        await AssertFieldError(await RegisterAsync(client, name, email, phone), field);
        Assert.Empty(await Api.EmailsAsync());
    }

    [Fact]
    public async Task Registration_counts_towards_the_sign_in_limit()
    {
        await using var host = Api.WithWebHostBuilder(builder => builder.UseSetting("RateLimiting:SignIn:PermitLimit", "2"));
        using var client = host.CreateShopClient();

        Assert.Equal(HttpStatusCode.Accepted, (await RegisterAsync(client, "Ana", "one@example.test")).StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, (await RegisterAsync(client, "Ana", "two@example.test")).StatusCode);
        await AssertProblem(await RegisterAsync(client, "Ana", "three@example.test"), HttpStatusCode.TooManyRequests, "TOO_MANY_REQUESTS");
        Assert.Equal(2, (await Api.EmailsAsync()).Count);
    }

    private static Task<HttpResponseMessage> RegisterAsync(
        HttpClient client, string name, string email, string? phone = null, string password = NewPassword) =>
        client.PostAsJsonAsync("/api/shop/auth/register", new { name, email, phone, password }, Ct);

    private Task<AppUser> LoginAsync(string email) =>
        Api.QueryAsync(db => db.Users.AsNoTracking().SingleAsync(u => u.NormalizedEmail == email.ToUpperInvariant(), Ct));

    private async Task<bool> IsConfirmTokenAsync(int userId, string token)
    {
        await using var scope = Api.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var user = await users.FindByIdAsync(userId.ToString(CultureInfo.InvariantCulture));
        return await users.VerifyUserTokenAsync(
            user!, ConfirmEmailTokenProvider.Name, UserManager<AppUser>.ConfirmEmailTokenPurpose, token);
    }

    private static string Without(string json, string property)
    {
        var node = System.Text.Json.Nodes.JsonNode.Parse(json)!.AsObject();
        node.Remove(property);
        return node.ToJsonString();
    }
}
