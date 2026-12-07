using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using RentalMimic.Api.Infrastructure.Errors;
using RentalMimic.Api.Infrastructure.Security;
using RentalMimic.Api.Modules.Auth;
using RentalMimic.IntegrationTests.Infrastructure;
using static RentalMimic.IntegrationTests.Infrastructure.ProblemDetailsTests;

namespace RentalMimic.IntegrationTests.Auth;

/// <summary>Two-factor sign-in (M10): turning it on and off, the two sign-in steps, recovery codes and the lockout.</summary>
public sealed class TwoFactorTests(ApiFactory api) : ApiTest(api)
{
    private const string Email = TestData.AucklandStaffEmail;

    [Fact]
    public async Task Turning_it_on_takes_a_code_from_a_new_key_and_gives_ten_recovery_codes()
    {
        await Api.CreateWorldAsync();
        using var client = await SignedInClientAsync(Email);
        using var elsewhere = await SignedInClientAsync(Email);

        var before = await client.GetFromJsonAsync<TwoFactorStatus>("/api/auth/two-factor", Json, Ct);
        var key = await (await client.SendJsonAsync(HttpMethod.Post, "/api/auth/two-factor/key")).ReadOkJsonAsync<AuthenticatorKeyResponse>();
        var wrong = await client.SendJsonAsync(HttpMethod.Post, "/api/auth/two-factor", new { code = Totp.WrongCode(key.SharedKey) });
        var codes = await (await client.SendJsonAsync(HttpMethod.Post, "/api/auth/two-factor", new { code = Totp.Code(key.SharedKey) }))
            .ReadOkJsonAsync<RecoveryCodesResponse>();
        var after = await client.GetFromJsonAsync<TwoFactorStatus>("/api/auth/two-factor", Json, Ct);
        var otherSession = await elsewhere.GetAsync(new Uri("/api/auth/me", UriKind.Relative), Ct);

        Assert.Equal(new TwoFactorStatus(false, 0), before);
        Assert.Matches("^([a-z2-7]{4} )+[a-z2-7]{1,4}$", key.SharedKey);
        Assert.StartsWith("otpauth://totp/rental-mimic:akl.staff%40example.test?secret=", key.AuthenticatorUri, StringComparison.Ordinal);
        Assert.EndsWith("&issuer=rental-mimic&digits=6", key.AuthenticatorUri, StringComparison.Ordinal);
        await AssertFieldError(wrong, "code");
        Assert.Equal(10, codes.RecoveryCodes.Distinct().Count());
        Assert.Equal(new TwoFactorStatus(true, 10), after);
        Assert.Equal(HttpStatusCode.Unauthorized, otherSession.StatusCode);
    }

    [Fact]
    public async Task Turning_it_on_needs_a_key_first_and_a_new_key_waits_until_it_is_off()
    {
        await Api.CreateWorldAsync();
        using var client = await SignedInClientAsync(Email);

        var withoutKey = await client.SendJsonAsync(HttpMethod.Post, "/api/auth/two-factor", new { code = "123456" });
        var key = await TurnOnAsync(client);
        var newKey = await client.SendJsonAsync(HttpMethod.Post, "/api/auth/two-factor/key");
        var again = await client.SendJsonAsync(HttpMethod.Post, "/api/auth/two-factor", new { code = Totp.Code(key) });

        await AssertProblem(withoutKey, HttpStatusCode.Conflict, TwoFactorEndpoints.TwoFactorOff);
        await AssertProblem(newKey, HttpStatusCode.Conflict, TwoFactorEndpoints.TwoFactorOn);
        await AssertProblem(again, HttpStatusCode.Conflict, TwoFactorEndpoints.TwoFactorOn);
    }

    [Fact]
    public async Task Sign_in_then_takes_a_code_after_the_password()
    {
        await Api.CreateWorldAsync();
        var key = await TurnOnForAsync(Email);
        using var client = CreateClient();

        var password = await LoginAsync(client, TestUsers.Password);
        var answer = await password.ReadOkJsonAsync<LoginResponse>();
        var cookies = password.Headers.GetValues("Set-Cookie").ToList();
        var between = await client.GetAsync(new Uri("/api/auth/me", UriKind.Relative), Ct);
        var code = await client.SendJsonAsync(HttpMethod.Post, "/api/auth/login/two-factor", new { code = Totp.Code(key) });
        var me = await code.ReadOkJsonAsync<MeResponse>();
        var after = await client.GetAsync(new Uri("/api/auth/me", UriKind.Relative), Ct);

        Assert.Equal(new LoginResponse(true, null), answer);
        var cookie = Assert.Single(cookies);
        Assert.StartsWith(AuthSetup.TwoFactorCookieName + "=", cookie, StringComparison.Ordinal);
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(HttpStatusCode.Unauthorized, between.StatusCode);
        Assert.Equal(Email, me.Email);
        Assert.Equal(HttpStatusCode.OK, after.StatusCode);
    }

    [Fact]
    public async Task A_recovery_code_signs_in_once()
    {
        await Api.CreateWorldAsync();
        using var owner = await SignedInClientAsync(Email);
        var recoveryCode = (await TurnOnWithCodesAsync(owner))[0];

        using var first = CreateClient();
        await LoginAsync(first, TestUsers.Password);
        var once = await first.SendJsonAsync(
            HttpMethod.Post, "/api/auth/login/two-factor", new { recoveryCode = " " + recoveryCode.ToLowerInvariant() + " " });
        using var second = CreateClient();
        await LoginAsync(second, TestUsers.Password);
        var twice = await second.SendJsonAsync(HttpMethod.Post, "/api/auth/login/two-factor", new { recoveryCode });
        var status = await owner.GetFromJsonAsync<TwoFactorStatus>("/api/auth/two-factor", Json, Ct);

        Assert.Equal(HttpStatusCode.OK, once.StatusCode);
        await AssertProblem(twice, HttpStatusCode.Unauthorized, AuthEndpoints.InvalidCredentials);
        Assert.Equal(9, status?.RecoveryCodesLeft);
    }

    [Fact]
    public async Task New_recovery_codes_end_the_old_ones()
    {
        await Api.CreateWorldAsync();
        using var owner = await SignedInClientAsync(Email);
        var first = await TurnOnWithCodesAsync(owner);

        var renewed = await (await owner.SendJsonAsync(HttpMethod.Post, "/api/auth/two-factor/recovery-codes"))
            .ReadOkJsonAsync<RecoveryCodesResponse>();
        using var client = CreateClient();
        await LoginAsync(client, TestUsers.Password);
        var old = await client.SendJsonAsync(HttpMethod.Post, "/api/auth/login/two-factor", new { recoveryCode = first[0] });
        var current = await client.SendJsonAsync(HttpMethod.Post, "/api/auth/login/two-factor", new { recoveryCode = renewed.RecoveryCodes[0] });

        Assert.Empty(first.Intersect(renewed.RecoveryCodes));
        Assert.Equal(HttpStatusCode.Unauthorized, old.StatusCode);
        Assert.Equal(HttpStatusCode.OK, current.StatusCode);
    }

    [Fact]
    public async Task Wrong_codes_count_towards_the_same_lockout_as_wrong_passwords()
    {
        await Api.CreateWorldAsync();
        var key = await TurnOnForAsync(Email);
        using var client = CreateClient();
        await LoginAsync(client, TestUsers.Password);

        var failures = new List<HttpResponseMessage>();
        for (var attempt = 0; attempt < 3; attempt++)
        {
            failures.Add(await client.SendJsonAsync(HttpMethod.Post, "/api/auth/login/two-factor", new { code = Totp.WrongCode(key) }));
        }

        failures.Add(await client.SendJsonAsync(HttpMethod.Post, "/api/auth/login/two-factor", new { recoveryCode = "AAAAA-AAAAA" }));
        failures.Add(await client.SendJsonAsync(HttpMethod.Post, "/api/auth/login/two-factor", new { code = Totp.WrongCode(key) }));
        var right = await client.SendJsonAsync(HttpMethod.Post, "/api/auth/login/two-factor", new { code = Totp.Code(key) });

        foreach (var failure in failures)
        {
            await AssertProblem(failure, HttpStatusCode.Unauthorized, AuthEndpoints.InvalidCredentials);
        }

        await AssertProblem(right, HttpStatusCode.Unauthorized, AuthEndpoints.InvalidCredentials);
        Assert.NotNull(await LockoutEndAsync());
    }

    [Fact]
    public async Task The_second_step_needs_the_password_step_within_five_minutes()
    {
        await Api.CreateWorldAsync();
        var key = await TurnOnForAsync(Email);
        using var fresh = CreateClient();
        using var late = CreateClient();

        var withoutPassword = await fresh.SendJsonAsync(HttpMethod.Post, "/api/auth/login/two-factor", new { code = Totp.Code(key) });
        await LoginAsync(late, TestUsers.Password);
        Api.Time.Advance(TimeSpan.FromMinutes(6));
        var afterSixMinutes = await late.SendJsonAsync(HttpMethod.Post, "/api/auth/login/two-factor", new { code = Totp.Code(key) });

        await AssertProblem(withoutPassword, HttpStatusCode.Unauthorized, AuthEndpoints.SignInAgain);
        await AssertProblem(afterSixMinutes, HttpStatusCode.Unauthorized, AuthEndpoints.SignInAgain);
    }

    [Fact]
    public async Task The_second_step_shares_the_sign_in_rate_limit()
    {
        await Api.CreateWorldAsync();
        var key = await TurnOnForAsync(Email);
        await using var host = Api.WithWebHostBuilder(builder => builder.UseSetting("RateLimiting:SignIn:PermitLimit", "3"));
        using var client = host.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });

        var password = await LoginAsync(client, TestUsers.Password);
        var wrong1 = await client.SendJsonAsync(HttpMethod.Post, "/api/auth/login/two-factor", new { code = Totp.WrongCode(key) });
        var wrong2 = await client.SendJsonAsync(HttpMethod.Post, "/api/auth/login/two-factor", new { code = Totp.WrongCode(key) });
        var refused = await client.SendJsonAsync(HttpMethod.Post, "/api/auth/login/two-factor", new { code = Totp.Code(key) });

        Assert.Equal(HttpStatusCode.OK, password.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, wrong1.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, wrong2.StatusCode);
        await AssertProblem(refused, HttpStatusCode.TooManyRequests, ErrorCodes.TooManyRequests);
    }

    [Fact]
    public async Task Turning_it_off_takes_a_code_and_sign_in_goes_back_to_the_password_alone()
    {
        await Api.CreateWorldAsync();
        using var client = await SignedInClientAsync(Email);
        var key = await TurnOnAsync(client);

        var wrong = await client.SendJsonAsync(HttpMethod.Delete, "/api/auth/two-factor", new { code = Totp.WrongCode(key) });
        var off = await client.SendJsonAsync(HttpMethod.Delete, "/api/auth/two-factor", new { code = Totp.Code(key) });
        var status = await client.GetFromJsonAsync<TwoFactorStatus>("/api/auth/two-factor", Json, Ct);
        using var fresh = CreateClient();
        var login = await (await LoginAsync(fresh, TestUsers.Password)).ReadOkJsonAsync<LoginResponse>();

        await AssertFieldError(wrong, "code");
        Assert.Equal(HttpStatusCode.NoContent, off.StatusCode);
        Assert.Equal(new TwoFactorStatus(false, 0), status);
        Assert.False(login.TwoFactorRequired);
        Assert.Equal(Email, login.User?.Email);
    }

    [Fact]
    public async Task An_admin_turns_it_off_for_a_user_who_lost_their_device()
    {
        var world = await Api.CreateWorldAsync();
        using var owner = await SignedInClientAsync(Email);
        await TurnOnAsync(owner);
        using var admin = await SignedInClientAsync(TestData.AdminEmail);

        var reset = await (await admin.SendJsonAsync(HttpMethod.Delete, $"/api/users/{world.AucklandStaff.Id}/two-factor"))
            .ReadOkJsonAsync<UserResponse>();
        var ownerSession = await owner.GetAsync(new Uri("/api/auth/me", UriKind.Relative), Ct);
        using var fresh = CreateClient();
        var login = await (await LoginAsync(fresh, TestUsers.Password)).ReadOkJsonAsync<LoginResponse>();

        Assert.False(reset.TwoFactorEnabled);
        Assert.Equal(HttpStatusCode.Unauthorized, ownerSession.StatusCode);
        Assert.False(login.TwoFactorRequired);
    }

    /// <summary>Gets a key and turns two-factor sign-in on for the client's user; returns the key.</summary>
    private static async Task<string> TurnOnAsync(HttpClient client)
    {
        var key = await (await client.SendJsonAsync(HttpMethod.Post, "/api/auth/two-factor/key")).ReadOkJsonAsync<AuthenticatorKeyResponse>();
        var on = await client.SendJsonAsync(HttpMethod.Post, "/api/auth/two-factor", new { code = Totp.Code(key.SharedKey) });
        Assert.Equal(HttpStatusCode.OK, on.StatusCode);
        return key.SharedKey;
    }

    private static async Task<IReadOnlyList<string>> TurnOnWithCodesAsync(HttpClient client)
    {
        var key = await (await client.SendJsonAsync(HttpMethod.Post, "/api/auth/two-factor/key")).ReadOkJsonAsync<AuthenticatorKeyResponse>();
        var on = await client.SendJsonAsync(HttpMethod.Post, "/api/auth/two-factor", new { code = Totp.Code(key.SharedKey) });
        return (await on.ReadOkJsonAsync<RecoveryCodesResponse>()).RecoveryCodes;
    }

    private async Task<string> TurnOnForAsync(string email)
    {
        using var client = await SignedInClientAsync(email);
        return await TurnOnAsync(client);
    }

    private static Task<HttpResponseMessage> LoginAsync(HttpClient client, string password) =>
        client.PostAsJsonAsync("/api/auth/login", new LoginRequest(Email, password), Ct);

    private async Task<DateTimeOffset?> LockoutEndAsync()
    {
        await using var scope = Api.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        return (await users.FindByEmailAsync(Email))?.LockoutEnd;
    }
}
