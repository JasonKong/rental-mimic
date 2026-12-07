using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.DependencyInjection;
using RentalMimic.Api.Infrastructure.Security;
using RentalMimic.IntegrationTests.Infrastructure;

namespace RentalMimic.IntegrationTests.Shop;

/// <summary>
/// The design's M12 separation, tried on every endpoint in the app's own route table, so a new
/// endpoint is in the matrix without anyone adding it: a customer's cookie opens no endpoint
/// for staff, and a staff cookie no endpoint for customers. The anonymous endpoints are listed
/// in <see cref="PublicAccessTests"/>.
/// </summary>
public sealed partial class SeparationTests(ApiFactory api) : ApiTest(api)
{
    private const string Email = "buyer@example.test";

    [Fact]
    public async Task A_customers_cookie_opens_no_staff_endpoint_and_a_staff_cookie_no_customer_endpoint()
    {
        await Api.CreateWorldAsync();
        var customer = await Api.CreateAccountAsync("Buyer Ltd", Email);
        await Api.CreateCustomerLoginAsync(Email, customer.Id);
        // One request per endpoint: more than the sign-in limit allows a client in a minute.
        await using var host = Api.WithWebHostBuilder(builder => builder.UseSetting("RateLimiting:SignIn:PermitLimit", "10000"));
        using var asCustomer = await host.SignedInShopClientAsync(Email);
        using var asStaff = host.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });
        (await asStaff.PostAsJsonAsync("/api/auth/login", new { email = TestData.AdminEmail, password = TestUsers.Password }, Ct))
            .EnsureSuccessStatusCode();
        var endpoints = SignedInEndpoints(host.Services);

        var opened = new List<string>();
        foreach (var (method, path, forCustomers) in endpoints)
        {
            using var request = new HttpRequestMessage(new HttpMethod(method), new Uri(path, UriKind.Relative));
            var response = await (forCustomers ? asStaff : asCustomer).SendAsync(request, Ct);
            if (response.StatusCode != HttpStatusCode.Unauthorized)
            {
                opened.Add($"{method} {path} as {(forCustomers ? "staff" : "a customer")}: {(int)response.StatusCode}");
            }
        }

        Assert.Empty(opened);
        Assert.Contains(endpoints, e => e.ForCustomers);
        Assert.Contains(endpoints, e => e.Path == "/api/users/1");
        // Each cookie still opens its own side.
        Assert.Equal(HttpStatusCode.OK, (await asCustomer.GetAsync(new Uri("/api/shop/me", UriKind.Relative), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await asStaff.GetAsync(new Uri("/api/auth/me", UriKind.Relative), Ct)).StatusCode);
    }

    /// <summary>
    /// Every method and route that needs sign-in, with each route value filled in so the route
    /// matches, and whether it is for customers (the <c>shop-customer</c> policy) or for staff.
    /// </summary>
    private static List<(string Method, string Path, bool ForCustomers)> SignedInEndpoints(IServiceProvider services) =>
        services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Where(e => e.Metadata.GetMetadata<IAllowAnonymous>() is null)
            .SelectMany(e => (e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? ["GET"])
                .Select(method => (
                    method,
                    Fill(e.RoutePattern),
                    e.Metadata.GetOrderedMetadata<IAuthorizeData>().Any(a => a.Policy == ShopSession.Policy))))
            .OrderBy(e => e.Item2, StringComparer.Ordinal)
            .ThenBy(e => e.method, StringComparer.Ordinal)
            .ToList();

    private static string Fill(RoutePattern pattern) =>
        Parameter().Replace(pattern.RawText ?? string.Empty, match =>
        {
            var policies = pattern.GetParameter(match.Groups["name"].Value)?.ParameterPolicies.Select(p => p.Content) ?? [];
            return policies.Contains("guid") ? Guid.Empty.ToString() : "1";
        });

    [GeneratedRegex(@"\{(?<name>[A-Za-z]+)[^}]*\}")]
    private static partial Regex Parameter();
}
