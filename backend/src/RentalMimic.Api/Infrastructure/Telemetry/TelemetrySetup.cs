using System.Diagnostics;
using Microsoft.AspNetCore.Http;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace RentalMimic.Api.Infrastructure.Telemetry;

/// <summary>
/// OpenTelemetry traces and metrics for the API's requests, its background jobs and the SQL
/// commands they send. They leave the process over OTLP, with the logs, only when
/// <c>OTEL_EXPORTER_OTLP_ENDPOINT</c> is set, as compose sets it for the Aspire dashboard;
/// otherwise nothing is exported.
/// </summary>
public static class TelemetrySetup
{
    public const string ServiceName = "rental-mimic";

    /// <summary>The standard OpenTelemetry setting, read from configuration like any other.</summary>
    public const string EndpointKey = "OTEL_EXPORTER_OTLP_ENDPOINT";

    /// <summary>
    /// A span for each run of a background job, so that the SQL a run sends sits under it, as a
    /// request's does.
    /// </summary>
    public static readonly ActivitySource Jobs = new("RentalMimic.Jobs");

    public static IServiceCollection AddTelemetry(
        this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        var telemetry = services.AddOpenTelemetry()
            .ConfigureResource(resource => resource
                .AddService(ServiceName)
                .AddAttributes([new("deployment.environment.name", environment.EnvironmentName)]))
            .WithTracing(tracing => tracing
                .AddAspNetCoreInstrumentation(options => options.Filter = IsTraced)
                .AddSqlClientInstrumentation()
                .AddSource(Jobs.Name))
            .WithMetrics(metrics => metrics
                .AddAspNetCoreInstrumentation()
                .AddSqlClientInstrumentation()
                .AddMeter("System.Runtime"));

        if (!string.IsNullOrWhiteSpace(configuration[EndpointKey]))
        {
            telemetry.UseOtlpExporter();
        }

        return services;
    }

    /// <summary>
    /// API requests, without the health check, which load balancers and scripts call every few
    /// seconds. The SPA's files are left out too: they say nothing about the API.
    /// </summary>
    internal static bool IsTraced(HttpContext context) =>
        context.Request.Path.StartsWithSegments("/api")
        && !context.Request.Path.StartsWithSegments("/api/health");
}
