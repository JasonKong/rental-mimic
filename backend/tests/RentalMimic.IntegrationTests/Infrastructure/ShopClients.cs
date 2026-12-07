using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using RentalMimic.Api.Infrastructure.Security;

namespace RentalMimic.IntegrationTests.Infrastructure;

/// <summary>
/// Keeps a customer's <c>Shop</c> cookie (M12) and sends it with every request, whatever its path.
/// A cookie container would judge the cookie's expiry by the real clock, while the API sets it by
/// the tests' clock; and sending it everywhere is how the separation tests try it on staff endpoints.
/// </summary>
public sealed class ShopCookieHandler : DelegatingHandler
{
    /// <summary>The cookie as the request sends it, <c>rm_shop=…</c>, or null when signed out.</summary>
    public string? Cookie { get; set; }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (Cookie is not null)
        {
            request.Headers.Add("Cookie", Cookie);
        }

        var response = await base.SendAsync(request, cancellationToken);
        if (response.Headers.TryGetValues("Set-Cookie", out var values))
        {
            foreach (var pair in values.Select(v => v.Split(';')[0].Trim()))
            {
                if (pair.StartsWith(ShopSession.CookieName + "=", StringComparison.Ordinal))
                {
                    Cookie = pair.Length > ShopSession.CookieName.Length + 1 ? pair : null;
                }
            }
        }

        return response;
    }
}

public static class ShopClients
{
    /// <summary>A storefront customer's client, over https like the staff clients, not signed in.</summary>
    public static HttpClient CreateShopClient(this WebApplicationFactory<Program> api) =>
        api.CreateDefaultClient(new Uri("https://localhost"), new ShopCookieHandler());

    /// <summary>A client signed in as the customer login <paramref name="email"/>, which must exist.</summary>
    public static async Task<HttpClient> SignedInShopClientAsync(this WebApplicationFactory<Program> api, string email)
    {
        var client = api.CreateShopClient();
        var response = await client.PostAsJsonAsync(
            "/api/shop/auth/login", new { email, password = TestUsers.Password }, TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
        return client;
    }
}
