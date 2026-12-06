using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using RentalMimic.IntegrationTests.Infrastructure;

namespace RentalMimic.IntegrationTests;

/// <summary>
/// The API serves a built SPA from its web root, as it does in the container image: files as they
/// are, <c>index.html</c> for client routes, and <c>/api</c> as without it.
/// </summary>
public sealed class SpaHostingTests(ApiFactory api) : ApiTest(api), IDisposable
{
    private const string IndexHtml = "<!doctype html><title>rental-mimic</title>";

    private readonly DirectoryInfo _webRoot = Directory.CreateTempSubdirectory("rental-mimic-spa-");

    public void Dispose() => _webRoot.Delete(recursive: true);

    private WebApplicationFactory<Program> WithSpa()
    {
        File.WriteAllText(Path.Combine(_webRoot.FullName, "index.html"), IndexHtml);
        Directory.CreateDirectory(Path.Combine(_webRoot.FullName, "assets"));
        File.WriteAllText(Path.Combine(_webRoot.FullName, "assets", "index-Bx1d2f3a.js"), "console.log('app');");
        return Api.WithWebHostBuilder(builder => builder.UseSetting(WebHostDefaults.WebRootKey, _webRoot.FullName));
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/orders/11")]
    [InlineData("/board?branchId=2")]
    public async Task Client_routes_get_the_app_without_signing_in(string path)
    {
        await using var host = WithSpa();
        using var client = host.CreateClient();

        var response = await client.GetAsync(new Uri(path, UriKind.Relative), Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(IndexHtml, await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal("no-cache", response.Headers.CacheControl?.ToString());
    }

    [Fact]
    public async Task Built_files_are_served_to_keep_and_missing_ones_are_not_found()
    {
        await using var host = WithSpa();
        using var client = host.CreateClient();

        var script = await client.GetAsync(new Uri("/assets/index-Bx1d2f3a.js", UriKind.Relative), Ct);
        var missing = await client.GetAsync(new Uri("/assets/index-gone.js", UriKind.Relative), Ct);

        Assert.Equal(HttpStatusCode.OK, script.StatusCode);
        Assert.Equal("text/javascript", script.Content.Headers.ContentType?.MediaType);
        Assert.Equal("public, max-age=31536000, immutable", script.Headers.CacheControl?.ToString());
        Assert.NotEqual(HttpStatusCode.OK, missing.StatusCode);
        Assert.DoesNotContain(IndexHtml, await missing.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("/api/health", HttpStatusCode.OK)]
    [InlineData("/api/orders", HttpStatusCode.Unauthorized)]
    [InlineData("/api/no-such-thing", HttpStatusCode.Unauthorized)]
    [InlineData("/api", HttpStatusCode.Unauthorized)]
    public async Task The_api_answers_as_it_does_without_the_app(string path, HttpStatusCode expected)
    {
        await using var host = WithSpa();
        using var client = host.CreateClient();

        var response = await client.GetAsync(new Uri(path, UriKind.Relative), Ct);

        Assert.Equal(expected, response.StatusCode);
        Assert.NotEqual("text/html", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Without_a_built_app_there_is_nothing_to_serve()
    {
        using var client = Api.CreateClient();

        var response = await client.GetAsync(new Uri("/orders/11", UriKind.Relative), Ct);

        Assert.NotEqual(HttpStatusCode.OK, response.StatusCode);
    }
}
