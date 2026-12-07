using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure.Security;
using RentalMimic.Api.Modules.Auth;
using RentalMimic.Api.Modules.Shop;
using RentalMimic.IntegrationTests.Infrastructure;
using static RentalMimic.IntegrationTests.Infrastructure.ProblemDetailsTests;

namespace RentalMimic.IntegrationTests.Shop;

/// <summary>
/// A forgotten password (M12): a reset link by email to a customer login only, which lasts 1 hour,
/// works once, ends every session and does not sign in.
/// </summary>
public sealed class ShopPasswordResetTests(ApiFactory api) : ApiTest(api)
{
    private const string Email = "ana@totara-earthworks.example";
    private const string NewPassword = "A-new-password-2027";

    [Fact]
    public async Task Forgetting_sends_a_reset_link_only_to_an_active_customer_login_and_answers_the_same_202()
    {
        await Api.CreateUserAsync("staff@mimic-hire.example", UserRole.Staff);
        var confirmed = await Api.CreateCustomerLoginAsync("confirmed@example.test", (await Api.CreateAccountAsync("Confirmed Ltd", "confirmed@example.test")).Id);
        var unconfirmed = await Api.CreateCustomerLoginAsync("unconfirmed@example.test");
        var disabled = await Api.CreateCustomerLoginAsync("disabled@example.test");
        await Api.QueryAsync(db => db.Users.Where(u => u.Id == disabled.Id).ExecuteUpdateAsync(s => s.SetProperty(u => u.IsActive, false), Ct));
        using var client = Api.CreateShopClient();

        var answers = new List<string>();
        foreach (var email in new[] { "CONFIRMED@example.test", "unconfirmed@example.test", "disabled@example.test", "staff@mimic-hire.example", "nobody@example.test" })
        {
            var response = await ForgotAsync(client, email);
            answers.Add($"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync(Ct)}");
        }

        Assert.All(answers, answer => Assert.Equal("202 ", answer));
        var emails = await Api.EmailsAsync();
        Assert.Equal(["confirmed@example.test", "unconfirmed@example.test"], emails.Select(e => e.To));
        Assert.All(emails, e => Assert.Equal((ShopEmails.Purposes.ResetPassword, "Reset your Mimic Hire password"), (e.Purpose, e.Subject)));
        var link = EmailTestData.LinkIn(emails[0]);
        Assert.Equal("http://localhost:5190/account/reset", link.GetLeftPart(UriPartial.Path));
        Assert.Equal(confirmed.Id.ToString(CultureInfo.InvariantCulture), EmailTestData.QueryValue(link, "id"));
        Assert.Equal(unconfirmed.Id.ToString(CultureInfo.InvariantCulture), EmailTestData.QueryValue(EmailTestData.LinkIn(emails[1]), "id"));
    }

    [Fact]
    public async Task Resetting_sets_the_password_ends_every_session_and_does_not_sign_in()
    {
        var login = await Api.CreateCustomerLoginAsync(Email, (await Api.CreateAccountAsync("Totara Earthworks Ltd", Email)).Id);
        using var signedIn = await Api.SignedInShopClientAsync(Email);
        using var client = Api.CreateShopClient();
        var (id, token) = await ForgotLinkAsync(client);

        var response = await ResetAsync(client, id, token, NewPassword);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.False(response.Headers.Contains("Set-Cookie"));
        Assert.Equal(HttpStatusCode.Unauthorized, (await signedIn.GetAsync(new Uri("/api/shop/me", UriKind.Relative), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await LoginAsync(client, TestUsers.Password)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(client, NewPassword)).StatusCode);

        var entry = (await Api.QueryAsync(db => db.Set<AuditEntry>().OrderBy(e => e.Id).ToListAsync(Ct)))
            .Single(e => e.Kind == AuditKind.CustomerPasswordReset);
        Assert.Equal((login.Id, login.Id, Email), (entry.ActorUserId, entry.SubjectUserId, entry.Email));
    }

    [Fact]
    public async Task A_link_works_once_and_for_1_hour()
    {
        await Api.CreateCustomerLoginAsync(Email);
        using var client = Api.CreateShopClient();
        var (id, first) = await ForgotLinkAsync(client);
        var (_, second) = await ForgotLinkAsync(client);

        Assert.Equal(HttpStatusCode.NoContent, (await ResetAsync(client, id, first, NewPassword)).StatusCode);
        await AssertProblem(await ResetAsync(client, id, first, "Yet-another-password-3"), HttpStatusCode.BadRequest, ShopConfirmation.TokenInvalid);
        // Any reset ends the links sent before it.
        await AssertProblem(await ResetAsync(client, id, second, "Yet-another-password-3"), HttpStatusCode.BadRequest, ShopConfirmation.TokenInvalid);

        var (_, late) = await ForgotLinkAsync(client);
        Api.Time.Advance(TimeSpan.FromHours(1).Add(TimeSpan.FromSeconds(1)));
        await AssertProblem(await ResetAsync(client, id, late, "Yet-another-password-3"), HttpStatusCode.BadRequest, ShopConfirmation.TokenInvalid);
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(client, NewPassword)).StatusCode);
    }

    [Fact]
    public async Task A_weak_password_is_a_field_error_and_the_link_still_works()
    {
        await Api.CreateCustomerLoginAsync(Email);
        using var client = Api.CreateShopClient();
        var (id, token) = await ForgotLinkAsync(client);

        await AssertFieldError(await ResetAsync(client, id, token, "short"), "password");

        Assert.Equal(HttpStatusCode.NoContent, (await ResetAsync(client, id, token, NewPassword)).StatusCode);
    }

    [Fact]
    public async Task A_confirmation_link_or_another_logins_link_is_not_a_reset_link()
    {
        await Api.CreateCustomerLoginAsync(Email);
        var staff = await Api.CreateUserAsync("mere@mimic-hire.example", UserRole.Staff);
        using var client = Api.CreateShopClient();
        Assert.Equal(HttpStatusCode.Accepted, (await client.PostAsJsonAsync(
            "/api/shop/auth/register", new { name = "Mere", email = "mere@example.test", phone = (string?)null, password = TestUsers.Password }, Ct)).StatusCode);
        var confirmLink = EmailTestData.LinkIn(Assert.Single(await Api.EmailsAsync()));
        var confirmId = int.Parse(EmailTestData.QueryValue(confirmLink, "id"), CultureInfo.InvariantCulture);
        var (id, token) = await ForgotLinkAsync(client);

        await AssertProblem(
            await ResetAsync(client, confirmId, EmailTestData.QueryValue(confirmLink, "token"), NewPassword),
            HttpStatusCode.BadRequest,
            ShopConfirmation.TokenInvalid);
        await AssertProblem(await ResetAsync(client, confirmId, token, NewPassword), HttpStatusCode.BadRequest, ShopConfirmation.TokenInvalid);
        await AssertProblem(await ResetAsync(client, staff.Id, token, NewPassword), HttpStatusCode.BadRequest, ShopConfirmation.TokenInvalid);
        Assert.Equal(HttpStatusCode.NoContent, (await ResetAsync(client, id, token, NewPassword)).StatusCode);
    }

    [Fact]
    public async Task Resetting_ends_a_lockout_from_wrong_passwords()
    {
        await Api.CreateCustomerLoginAsync(Email);
        using var client = Api.CreateShopClient();
        for (var attempt = 0; attempt < 5; attempt++)
        {
            await LoginAsync(client, "Wrong-password-1");
        }

        Assert.Equal(HttpStatusCode.Unauthorized, (await LoginAsync(client, TestUsers.Password)).StatusCode);
        var (id, token) = await ForgotLinkAsync(client);

        Assert.Equal(HttpStatusCode.NoContent, (await ResetAsync(client, id, token, NewPassword)).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(client, NewPassword)).StatusCode);
    }

    private async Task<(int Id, string Token)> ForgotLinkAsync(HttpClient client)
    {
        var before = (await Api.EmailsAsync()).Count;
        Assert.Equal(HttpStatusCode.Accepted, (await ForgotAsync(client, Email)).StatusCode);
        var link = EmailTestData.LinkIn((await Api.EmailsAsync())[before]);
        return (int.Parse(EmailTestData.QueryValue(link, "id"), CultureInfo.InvariantCulture), EmailTestData.QueryValue(link, "token"));
    }

    private static Task<HttpResponseMessage> ForgotAsync(HttpClient client, string email) =>
        client.PostAsJsonAsync("/api/shop/auth/forgot", new { email }, Ct);

    private static Task<HttpResponseMessage> ResetAsync(HttpClient client, int id, string token, string password) =>
        client.PostAsJsonAsync("/api/shop/auth/reset", new { id, token, password }, Ct);

    private static Task<HttpResponseMessage> LoginAsync(HttpClient client, string password) =>
        client.PostAsJsonAsync("/api/shop/auth/login", new { email = Email, password }, Ct);
}
