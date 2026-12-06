using System.Net;
using System.Net.Http.Json;
using System.Text;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using RentalMimic.Api.Infrastructure;
using RentalMimic.Api.Infrastructure.Http;
using RentalMimic.Api.Infrastructure.Security;
using RentalMimic.Api.Modules.Auth;
using RentalMimic.IntegrationTests.Infrastructure;
using static RentalMimic.IntegrationTests.Infrastructure.ProblemDetailsTests;

namespace RentalMimic.IntegrationTests;

/// <summary>The security headers, the sign-in limit, and the session cookie in the demo container.</summary>
public sealed class SecurityTests(ApiFactory api) : ApiTest(api)
{
    private const string Email = "admin@example.test";

    public static TheoryData<string, string> Requests() => new()
    {
        { "GET", "/api/health" },
        { "GET", "/api/orders" },
        { "GET", "/api/no-such-thing" },
        { "POST", "/api/auth/login" },
    };

    [Theory]
    [MemberData(nameof(Requests))]
    public async Task Every_response_carries_the_security_headers(string method, string path)
    {
        using var client = CreateClient();
        using var request = new HttpRequestMessage(new HttpMethod(method), new Uri(path, UriKind.Relative));
        if (method == "POST")
        {
            request.Content = new StringContent("email=a&password=b", Encoding.UTF8, "text/plain"); // Refused with 415.
        }

        using var response = await client.SendAsync(request, Ct);

        Assert.Equal(SecurityHeadersMiddleware.ContentSecurityPolicy, Header(response, "Content-Security-Policy"));
        Assert.Equal("nosniff", Header(response, "X-Content-Type-Options"));
        Assert.Equal("DENY", Header(response, "X-Frame-Options"));
        Assert.Equal("no-referrer", Header(response, "Referrer-Policy"));
        Assert.Equal("same-origin", Header(response, "Cross-Origin-Opener-Policy"));
        Assert.Equal("same-origin", Header(response, "Cross-Origin-Resource-Policy"));
        Assert.Equal(SecurityHeadersMiddleware.PermissionsPolicy, Header(response, "Permissions-Policy"));
    }

    [Fact]
    public async Task Sign_in_attempts_are_limited_per_client_address()
    {
        await Api.CreateUserAsync(Email, UserRole.Admin);
        await using var host = Api.WithWebHostBuilder(builder => builder.UseSetting("RateLimiting:SignIn:PermitLimit", "3"));
        using var client = host.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });

        var allowed = new List<HttpStatusCode>();
        for (var attempt = 0; attempt < 3; attempt++)
        {
            allowed.Add((await LoginAsync(client, "Wrong-password-1")).StatusCode);
        }

        var refused = await LoginAsync(client, TestUsers.Password);
        var health = await client.GetAsync(new Uri("/api/health", UriKind.Relative), Ct);

        Assert.All(allowed, status => Assert.Equal(HttpStatusCode.Unauthorized, status));
        await AssertProblem(refused, HttpStatusCode.TooManyRequests, "TOO_MANY_REQUESTS");
        var retryAfter = refused.Headers.RetryAfter?.Delta;
        Assert.InRange(retryAfter ?? TimeSpan.Zero, TimeSpan.FromSeconds(1), TimeSpan.FromMinutes(1));
        Assert.False(refused.Headers.Contains("Set-Cookie"));
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
    }

    [Fact]
    public async Task The_demo_over_plain_http_sends_the_cookie_without_secure()
    {
        await Api.CreateUserAsync(Email, UserRole.Admin);
        await using var host = Api.WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment(AppEnvironments.Demo);
            builder.UseSetting("Seed:OnStartup", "false");
        });
        using var client = host.CreateClient();

        var response = await LoginAsync(client, TestUsers.Password);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var cookie = Assert.Single(response.Headers.GetValues("Set-Cookie"));
        var attributes = cookie.Split(';', StringSplitOptions.TrimEntries).Skip(1).Select(a => a.ToLowerInvariant()).ToList();
        Assert.StartsWith(AuthSetup.CookieName + "=", cookie, StringComparison.Ordinal);
        Assert.Contains("httponly", attributes);
        Assert.Contains("samesite=strict", attributes);
        Assert.DoesNotContain("secure", attributes);
    }

    private static Task<HttpResponseMessage> LoginAsync(HttpClient client, string password) =>
        client.PostAsJsonAsync("/api/auth/login", new LoginRequest(Email, password), Ct);

    private static string? Header(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues(name, out var values) || response.Content.Headers.TryGetValues(name, out values)
            ? string.Join(", ", values)
            : null;
}
