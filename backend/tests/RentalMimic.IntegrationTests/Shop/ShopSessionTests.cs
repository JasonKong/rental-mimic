using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Infrastructure.Security;
using RentalMimic.Api.Modules.Auth;
using RentalMimic.Api.Modules.Shop;
using RentalMimic.IntegrationTests.Infrastructure;
using static RentalMimic.IntegrationTests.Infrastructure.ProblemDetailsTests;

namespace RentalMimic.IntegrationTests.Shop;

/// <summary>Customers' sign-in and sessions on the storefront (M12): the <c>Shop</c> cookie, every way in that fails, and every way a session ends.</summary>
public sealed class ShopSessionTests(ApiFactory api) : ApiTest(api)
{
    private const string Email = "buyer@example.test";

    [Fact]
    public async Task Signing_in_answers_with_the_account_and_a_lax_cookie_for_the_shop_api_that_lasts_14_days()
    {
        var customer = await Api.CreateAccountAsync("Buyer Ltd", Email, phone: "021 555 0199");
        await Api.CreateCustomerLoginAsync(Email, customer.Id);
        using var client = Api.CreateShopClient();

        var response = await LoginAsync(client, Email, TestUsers.Password);

        Assert.Equal(new ShopMeResponse(Email, true, "Buyer Ltd", "021 555 0199", customer.Id), await response.ReadOkJsonAsync<ShopMeResponse>());
        var cookie = Assert.Single(response.Headers.GetValues("Set-Cookie"));
        var attributes = cookie.Split(';', StringSplitOptions.TrimEntries).Skip(1).Select(a => a.ToLowerInvariant()).ToList();
        Assert.StartsWith(ShopSession.CookieName + "=", cookie, StringComparison.Ordinal);
        Assert.Contains("path=/api/shop", attributes);
        Assert.Contains("httponly", attributes);
        Assert.Contains("secure", attributes);
        Assert.Contains("samesite=lax", attributes);
        var expires = DateTimeOffset.Parse(attributes.Single(a => a.StartsWith("expires=", StringComparison.Ordinal))[8..], CultureInfo.InvariantCulture);
        Assert.Equal(Api.Time.GetUtcNow().AddDays(14), expires, TimeSpan.FromSeconds(1));
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(new Uri("/api/shop/me", UriKind.Relative), Ct)).StatusCode);
    }

    [Fact]
    public async Task A_login_whose_email_is_not_confirmed_signs_in_and_the_answer_says_so()
    {
        var login = await Api.CreateCustomerLoginAsync(Email);
        await using (var scope = Api.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
            var user = await users.FindByIdAsync(login.Id.ToString(CultureInfo.InvariantCulture));
            await users.SetPhoneNumberAsync(user!, "027 555 0123");
        }

        using var client = Api.CreateShopClient();

        var me = await (await LoginAsync(client, Email, TestUsers.Password)).ReadOkJsonAsync<ShopMeResponse>();

        Assert.Equal(new ShopMeResponse(Email, false, "buyer", "027 555 0123", null), me);
    }

    [Fact]
    public async Task Every_failure_gets_the_same_401_and_is_recorded_without_saying_whose_email_it_is()
    {
        await Api.CreateWorldAsync();
        await Api.CreateCustomerLoginAsync(Email);
        var disabled = await Api.CreateCustomerLoginAsync("closed@example.test");
        var locked = await Api.CreateCustomerLoginAsync("locked@example.test");
        await using (var scope = Api.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
            var closed = await users.FindByIdAsync(disabled.Id.ToString(CultureInfo.InvariantCulture));
            closed!.IsActive = false;
            await users.UpdateAsync(closed);
            await users.SetLockoutEndDateAsync(
                (await users.FindByIdAsync(locked.Id.ToString(CultureInfo.InvariantCulture)))!, DateTimeOffset.UtcNow.AddMinutes(5));
        }

        using var client = Api.CreateShopClient();
        var attempts = new[]
        {
            (Email, "Wrong-password-1"),
            ("nobody@example.test", TestUsers.Password),
            (TestData.AucklandStaffEmail, TestUsers.Password),
            ("closed@example.test", TestUsers.Password),
            ("locked@example.test", TestUsers.Password),
        };

        var answers = new List<string>();
        foreach (var (email, password) in attempts)
        {
            var response = await LoginAsync(client, email, password);
            await AssertProblem(response, HttpStatusCode.Unauthorized, AuthEndpoints.InvalidCredentials);
            Assert.False(response.Headers.Contains("Set-Cookie"));
            answers.Add(await WithoutTraceAsync(response));
        }

        Assert.Single(answers.Distinct());
        var log = await Api.QueryAsync(d => d.Set<AuditEntry>().OrderBy(e => e.Id).ToListAsync(Ct));
        Assert.Equal(
            attempts.Select(a => (AuditKind.SignInFailed, (int?)null, (int?)null, (string?)a.Item1, "Sign-in to the storefront failed.")),
            log.Select(e => (e.Kind, e.ActorUserId, e.SubjectUserId, e.Email, e.Details)));
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(new Uri("/api/shop/me", UriKind.Relative), Ct)).StatusCode);
    }

    [Fact]
    public async Task Five_wrong_passwords_in_a_row_lock_the_login_for_five_minutes()
    {
        await Api.CreateCustomerLoginAsync(Email);
        using var client = Api.CreateShopClient();
        var before = DateTimeOffset.UtcNow;
        for (var attempt = 0; attempt < 5; attempt++)
        {
            await LoginAsync(client, Email, "Wrong-password-1");
        }

        var after = DateTimeOffset.UtcNow;
        var whileLocked = await LoginAsync(client, Email, TestUsers.Password);

        await AssertProblem(whileLocked, HttpStatusCode.Unauthorized, AuthEndpoints.InvalidCredentials);
        // Identity's lockout reads the system clock, not TimeProvider (see the staff test).
        var lockoutEnd = await Api.QueryAsync(d => d.Users.Where(u => u.Email == Email).Select(u => u.LockoutEnd).SingleAsync(Ct));
        Assert.NotNull(lockoutEnd);
        Assert.InRange(lockoutEnd.Value, before.AddMinutes(5), after.AddMinutes(5));
    }

    [Fact]
    public async Task Customer_sign_in_counts_towards_the_sign_in_limit()
    {
        await Api.CreateCustomerLoginAsync(Email);
        await using var host = Api.WithWebHostBuilder(builder => builder.UseSetting("RateLimiting:SignIn:PermitLimit", "3"));
        using var client = host.CreateShopClient();

        var statuses = new List<HttpStatusCode>();
        for (var attempt = 0; attempt < 3; attempt++)
        {
            statuses.Add((await LoginAsync(client, Email, "Wrong-password-1")).StatusCode);
        }

        var refused = await LoginAsync(client, Email, TestUsers.Password);

        Assert.All(statuses, status => Assert.Equal(HttpStatusCode.Unauthorized, status));
        await AssertProblem(refused, HttpStatusCode.TooManyRequests, "TOO_MANY_REQUESTS");
        Assert.False(refused.Headers.Contains("Set-Cookie"));
    }

    [Fact]
    public async Task The_account_needs_a_customers_session()
    {
        await Api.CreateWorldAsync();
        using var anonymous = Api.CreateShopClient();
        using var staff = await SignedInClientAsync(TestData.AdminEmail);

        await AssertProblem(
            await anonymous.GetAsync(new Uri("/api/shop/me", UriKind.Relative), Ct), HttpStatusCode.Unauthorized, "UNAUTHENTICATED");
        await AssertProblem(
            await staff.GetAsync(new Uri("/api/shop/me", UriKind.Relative), Ct), HttpStatusCode.Unauthorized, "UNAUTHENTICATED");
    }

    [Fact]
    public async Task Signing_out_ends_the_session_and_both_are_recorded()
    {
        var login = await Api.CreateCustomerLoginAsync(Email);
        using var client = await Api.SignedInShopClientAsync(Email);
        Api.Time.Advance(TimeSpan.FromMinutes(1));

        var signedOut = await client.PostAsync(new Uri("/api/shop/auth/logout", UriKind.Relative), content: null, Ct);
        var me = await client.GetAsync(new Uri("/api/shop/me", UriKind.Relative), Ct);
        var again = await client.PostAsync(new Uri("/api/shop/auth/logout", UriKind.Relative), content: null, Ct);

        Assert.Equal(HttpStatusCode.NoContent, signedOut.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, me.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, again.StatusCode);
        var log = await Api.QueryAsync(d => d.Set<AuditEntry>().OrderBy(e => e.Id).ToListAsync(Ct));
        Assert.Equal(
            [
                (AuditKind.SignedIn, login.Id, login.Id, Email, "Signed in to the storefront with a password."),
                (AuditKind.SignedOut, login.Id, login.Id, null, "Signed out of the storefront."),
            ],
            log.Select(e => (e.Kind, e.ActorUserId, e.SubjectUserId, e.Email, e.Details)));
    }

    [Theory]
    [InlineData("a new security stamp")]
    [InlineData("a disabled login")]
    public async Task A_session_ends_at_its_next_request_after(string change)
    {
        var login = await Api.CreateCustomerLoginAsync(Email);
        using var client = await Api.SignedInShopClientAsync(Email);
        await using (var scope = Api.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
            var user = (await users.FindByIdAsync(login.Id.ToString(CultureInfo.InvariantCulture)))!;
            if (change == "a new security stamp")
            {
                await users.UpdateSecurityStampAsync(user);
            }
            else
            {
                user.IsActive = false;
                await users.UpdateAsync(user);
            }
        }

        var me = await client.GetAsync(new Uri("/api/shop/me", UriKind.Relative), Ct);

        await AssertProblem(me, HttpStatusCode.Unauthorized, "UNAUTHENTICATED");
    }

    [Fact]
    public async Task Another_instance_of_the_api_reads_the_cookie_because_the_keys_are_in_the_database()
    {
        await Api.CreateCustomerLoginAsync(Email);
        var cookies = new ShopCookieHandler();
        using (var first = Api.CreateDefaultClient(new Uri("https://localhost"), cookies))
        {
            (await LoginAsync(first, Email, TestUsers.Password)).EnsureSuccessStatusCode();
        }

        await using var second = Api.WithWebHostBuilder(_ => { });
        using var client = second.CreateDefaultClient(new Uri("https://localhost"), new ShopCookieHandler { Cookie = cookies.Cookie });

        var me = await client.GetAsync(new Uri("/api/shop/me", UriKind.Relative), Ct);

        Assert.Equal(HttpStatusCode.OK, me.StatusCode);
        Assert.NotEqual(0, await Api.QueryAsync(d => d.DataProtectionKeys.CountAsync(Ct)));
    }

    [Fact]
    public async Task The_audit_log_records_the_visitor_the_storefront_names()
    {
        const string token = "a-made-up-storefront-token";
        await Api.CreateCustomerLoginAsync(Email);
        await using var host = Api.WithWebHostBuilder(builder => builder.UseSetting("Storefront:ApiToken", token));
        using var client = host.CreateShopClient();

        foreach (var visitor in new[] { "203.0.113.7", "not an address" })
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri("/api/shop/auth/login", UriKind.Relative))
            {
                Content = JsonContent.Create(new { email = Email, password = "Wrong-password-1" }),
            };
            request.Headers.Add(ClientAddress.TokenHeader, token);
            request.Headers.Add(ClientAddress.VisitorHeader, visitor);
            await client.SendAsync(request, Ct);
        }

        var addresses = await Api.QueryAsync(d => d.Set<AuditEntry>().OrderBy(e => e.Id).Select(e => e.IpAddress).ToListAsync(Ct));
        Assert.Equal(["203.0.113.7", null], addresses);
    }

    private static Task<HttpResponseMessage> LoginAsync(HttpClient client, string email, string password) =>
        client.PostAsJsonAsync("/api/shop/auth/login", new { email, password }, Ct);

    private static async Task<string> WithoutTraceAsync(HttpResponseMessage response)
    {
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        return string.Join("; ", json.RootElement.EnumerateObject().Where(p => p.Name != "traceId").Select(p => $"{p.Name}={p.Value}"));
    }
}
