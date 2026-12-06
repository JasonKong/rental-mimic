using System.Diagnostics;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using RentalMimic.IntegrationTests.Infrastructure;

namespace RentalMimic.IntegrationTests;

/// <summary>
/// What the API records for OpenTelemetry, caught by in-memory exporters on a host of its own
/// instead of being sent over OTLP.
/// </summary>
public sealed class TelemetryTests(ApiFactory api) : ApiTest(api)
{
    [Fact]
    public async Task A_request_is_traced_with_its_SQL_commands_and_measured()
    {
        await Api.CreateWorldAsync();
        var spans = new List<Activity>();
        var metrics = new List<MetricSnapshot>();

        await using (var host = Api.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.ConfigureOpenTelemetryTracerProvider(tracing => tracing.AddInMemoryExporter(spans));
            services.ConfigureOpenTelemetryMeterProvider(meters => meters.AddInMemoryExporter(metrics));
        })))
        {
            using var client = host.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });
            var login = await client.PostAsJsonAsync("/api/auth/login", new { email = TestData.AdminEmail, password = TestUsers.Password }, Ct);
            login.EnsureSuccessStatusCode();
            (await client.GetAsync(new Uri("/api/branches", UriKind.Relative), Ct)).EnsureSuccessStatusCode();
            (await client.GetAsync(new Uri("/api/health", UriKind.Relative), Ct)).EnsureSuccessStatusCode();
            (await client.GetAsync(new Uri("/index.html", UriKind.Relative), Ct)).Dispose();

            Assert.True(host.Services.GetRequiredService<TracerProvider>().ForceFlush());
            Assert.True(host.Services.GetRequiredService<MeterProvider>().ForceFlush());
        }

        var requests = spans.Where(span => span.Kind == ActivityKind.Server).ToList();
        var branches = Assert.Single(requests, span => Path(span) == "/api/branches");
        Assert.Equal("/api/branches/", branches.GetTagItem("http.route")); // The group's "/" endpoint.
        Assert.Equal(200, branches.GetTagItem("http.response.status_code"));
        Assert.Contains(requests, span => Path(span) == "/api/auth/login");
        Assert.DoesNotContain(requests, span => Path(span) is "/api/health" or "/index.html");

        var sql = spans
            .Where(span => span.Kind == ActivityKind.Client && span.TraceId == branches.TraceId)
            .ToList();
        Assert.NotEmpty(sql);
        Assert.All(sql, span => Assert.Equal(ApiFactory.AppDatabase, span.GetTagItem("db.namespace")));
        Assert.Contains(sql, span => (span.GetTagItem("db.query.text") as string)?.Contains("[Branches]", StringComparison.Ordinal) == true);

        var names = metrics.Select(metric => metric.Name).ToHashSet();
        Assert.Contains("http.server.request.duration", names);
        Assert.Contains("db.client.operation.duration", names);
    }

    private static string? Path(Activity span) => span.GetTagItem("url.path") as string;
}
