using System.Net.Http.Json;
using RentalMimic.Api.Infrastructure;
using RentalMimic.IntegrationTests.Infrastructure;

namespace RentalMimic.IntegrationTests;

public sealed class HealthTests(ApiFactory api) : ApiTest(api)
{
    [Fact]
    public async Task Health_returns_ok()
    {
        using var client = Api.CreateClient();

        var response = await client.GetAsync(new Uri("/api/health", UriKind.Relative), Ct);

        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<HealthResponse>(Ct);
        Assert.Equal("ok", body?.Status);
    }
}
