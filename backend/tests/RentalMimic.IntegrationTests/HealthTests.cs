using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using RentalMimic.Api.Infrastructure;

namespace RentalMimic.IntegrationTests;

public sealed class HealthTests(WebApplicationFactory<Program> factory)
    : IClassFixture<WebApplicationFactory<Program>>
{
    [Fact]
    public async Task Health_returns_ok()
    {
        var ct = TestContext.Current.CancellationToken;
        using var client = factory.CreateClient();

        var response = await client.GetAsync(new Uri("/api/health", UriKind.Relative), ct);

        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<HealthResponse>(ct);
        Assert.Equal("ok", body?.Status);
    }
}
