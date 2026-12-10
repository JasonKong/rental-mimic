using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using RentalMimic.Api.Infrastructure.Security;
using RentalMimic.Api.Modules.Catalogue;
using RentalMimic.IntegrationTests.Infrastructure;
using static RentalMimic.IntegrationTests.Infrastructure.ProblemDetailsTests;

namespace RentalMimic.IntegrationTests.Shop;

/// <summary>
/// The design's M11 rules on who reaches the public API: anyone, without signing in, and nothing
/// else opens; one client address may make a limited number of requests a minute; the
/// storefront's own reads are not counted, and the visitors it passes requests on for are.
/// </summary>
public sealed class PublicAccessTests(ApiFactory api) : ApiTest(api)
{
    private const string Token = "a-made-up-storefront-token";

    /// <summary>
    /// The image also serves the back office's files without sign-in; the tests run without them.
    /// The payment provider's webhook (M14) takes no sign-in: its events are signed instead.
    /// </summary>
    [Fact]
    public void Only_the_public_api_health_the_sign_ins_the_storefronts_account_endpoints_and_the_payment_webhook_answer_without_sign_in()
    {
        var anonymous = Api.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Where(e => e.Metadata.GetMetadata<IAllowAnonymous>() is not null)
            .Select(e => e.RoutePattern.RawText ?? "")
            .Where(route => !route.StartsWith("/api/public/", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)
            .ToList();

        Assert.Equal(
            [
                "/api/auth/login", "/api/auth/login/two-factor", "/api/auth/logout", "/api/health", "/api/health/live", "/api/health/ready", "/api/hooks/stripe",
                "/api/shop/auth/confirm", "/api/shop/auth/confirm/resend", "/api/shop/auth/forgot", "/api/shop/auth/login",
                "/api/shop/auth/logout", "/api/shop/auth/register", "/api/shop/auth/reset",
            ],
            anonymous);
    }

    [Fact]
    public async Task Every_public_endpoint_answers_without_sign_in()
    {
        await Api.CreateProductAsync(await Api.CreateCategoryAsync("Excavators", await Api.CreateCategoryAsync("Earthmoving")), "EXC-17", "Mini excavator");
        await Api.CreateBranchAsync(await Api.CreateRegionAsync("NTH", "North"), "AKL01", "Auckland");
        using var client = CreateClient();

        foreach (var path in new[]
        {
            "/api/public/categories", "/api/public/products", "/api/public/products/mini-excavator",
            "/api/public/branches", "/api/public/branches/auckland", "/api/public/rates?product=mini-excavator",
        })
        {
            Assert.Equal(HttpStatusCode.OK, (await client.SendJsonAsync(HttpMethod.Get, path)).StatusCode);
        }
    }

    [Fact]
    public async Task A_client_address_over_the_public_limit_gets_429_with_Retry_After()
    {
        await using var host = LimitedHost();
        using var client = Client(host);

        var allowed = new List<HttpStatusCode>();
        for (var request = 0; request < 3; request++)
        {
            allowed.Add((await GetAsync(client)).StatusCode);
        }

        var refused = await GetAsync(client);

        Assert.All(allowed, status => Assert.Equal(HttpStatusCode.OK, status));
        await AssertProblem(refused, HttpStatusCode.TooManyRequests, "TOO_MANY_REQUESTS");
        Assert.InRange(int.Parse(Assert.Single(refused.Headers.GetValues("Retry-After")), System.Globalization.CultureInfo.InvariantCulture), 1, 60);
        using var problem = JsonDocument.Parse(await refused.Content.ReadAsStringAsync(Ct));
        Assert.Equal("Too many requests.", problem.RootElement.GetProperty("title").GetString());
    }

    [Fact]
    public async Task The_storefronts_own_reads_are_not_counted_and_each_visitor_it_names_is()
    {
        await using var host = LimitedHost();
        using var client = Client(host);

        var own = new List<HttpStatusCode>();
        for (var request = 0; request < 5; request++)
        {
            own.Add((await GetAsync(client, Token)).StatusCode);
        }

        var first = new List<HttpStatusCode>();
        for (var request = 0; request < 4; request++)
        {
            first.Add((await GetAsync(client, Token, visitor: "203.0.113.7")).StatusCode);
        }

        var second = await GetAsync(client, Token, visitor: "203.0.113.8");

        Assert.All(own, status => Assert.Equal(HttpStatusCode.OK, status));
        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.TooManyRequests], first);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
    }

    [Fact]
    public async Task Without_the_storefronts_token_the_visitor_header_is_ignored()
    {
        await using var host = LimitedHost();
        using var client = Client(host);

        var statuses = new List<HttpStatusCode>();
        for (var request = 0; request < 4; request++)
        {
            // A different visitor each time would get a fresh allowance if the header were trusted.
            statuses.Add((await GetAsync(client, "not-the-token", visitor: $"203.0.113.{request}")).StatusCode);
        }

        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.TooManyRequests], statuses);
    }

    [Fact]
    public async Task Pictures_are_not_counted_against_the_public_limit()
    {
        var product = await Api.CreateProductAsync(
            await Api.CreateCategoryAsync("Excavators", await Api.CreateCategoryAsync("Earthmoving")), "EXC-17", "Mini excavator");
        var image = await Api.CreateImageAsync(product, "The front.");
        await using var host = LimitedHost();
        using var client = Client(host);

        var statuses = new List<HttpStatusCode>();
        for (var request = 0; request < 5; request++)
        {
            var response = await client.GetAsync(new Uri(ProductImageEndpoints.ImageUrlPrefix + image.Key, UriKind.Relative), Ct);
            statuses.Add(response.StatusCode);
        }

        Assert.All(statuses, status => Assert.Equal(HttpStatusCode.OK, status));
    }

    private WebApplicationFactory<Program> LimitedHost() => Api.WithWebHostBuilder(builder =>
    {
        builder.UseSetting("RateLimiting:Public:PermitLimit", "3");
        builder.UseSetting("Storefront:ApiToken", Token);
    });

    private static HttpClient Client(WebApplicationFactory<Program> host) =>
        host.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });

    private static async Task<HttpResponseMessage> GetAsync(HttpClient client, string? token = null, string? visitor = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri("/api/public/categories", UriKind.Relative));
        if (token is not null)
        {
            request.Headers.Add(ClientAddress.TokenHeader, token);
        }

        if (visitor is not null)
        {
            request.Headers.Add(ClientAddress.VisitorHeader, visitor);
        }

        var response = await client.SendAsync(request, Ct);
        await response.Content.LoadIntoBufferAsync(Ct);
        return response;
    }
}
