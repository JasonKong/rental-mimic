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

    [Fact]
    public async Task Live_answers_without_signing_in()
    {
        using var client = Api.CreateClient();

        var response = await client.GetAsync(new Uri("/api/health/live", UriKind.Relative), Ct);

        response.EnsureSuccessStatusCode();
        Assert.Equal("ok", (await response.Content.ReadFromJsonAsync<HealthResponse>(Ct))?.Status);
    }

    [Fact]
    public async Task Ready_answers_when_the_database_does()
    {
        using var client = Api.CreateClient();

        var response = await client.GetAsync(new Uri("/api/health/ready", UriKind.Relative), Ct);

        response.EnsureSuccessStatusCode();
        Assert.Equal("ok", (await response.Content.ReadFromJsonAsync<HealthResponse>(Ct))?.Status);
    }

    [Fact]
    public async Task Ready_answers_503_when_the_database_is_down_but_live_still_answers()
    {
        // Nothing listens on port 1, so every connection fails at once.
        await using var down = Api.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("ConnectionStrings:RentalMimic", "Server=127.0.0.1,1;Database=x;User Id=sa;Password=x;Connect Timeout=1;Encrypt=False");
            builder.UseSetting("Database:MigrateOnStartup", "false");
        });
        using var client = down.CreateClient();

        var ready = await client.GetAsync(new Uri("/api/health/ready", UriKind.Relative), Ct);
        var live = await client.GetAsync(new Uri("/api/health/live", UriKind.Relative), Ct);

        Assert.Equal(System.Net.HttpStatusCode.ServiceUnavailable, ready.StatusCode);
        Assert.Equal("unavailable", (await ready.Content.ReadFromJsonAsync<HealthResponse>(Ct))?.Status);
        live.EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task The_probes_are_not_in_the_OpenAPI_document()
    {
        var document = await File.ReadAllTextAsync(
            Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "..", "openapi", "rental-mimic.json"), Ct);

        Assert.DoesNotContain("/api/health/live", document, StringComparison.Ordinal);
        Assert.DoesNotContain("/api/health/ready", document, StringComparison.Ordinal);
    }
}
