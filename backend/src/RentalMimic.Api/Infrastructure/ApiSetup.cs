using System.Text.Json.Serialization;
using FluentValidation;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Infrastructure.Email;
using RentalMimic.Api.Infrastructure.Errors;
using RentalMimic.Api.Infrastructure.Idempotency;
using RentalMimic.Api.Infrastructure.OpenApi;
using RentalMimic.Api.Infrastructure.Security;
using RentalMimic.Api.Infrastructure.Storage;
using RentalMimic.Api.Infrastructure.Telemetry;

namespace RentalMimic.Api.Infrastructure;

public static class ApiSetup
{
    public static IServiceCollection AddApiInfrastructure(
        this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        services.AddSingleton(StartedClock.For(environment, configuration));
        services.AddHttpContextAccessor();
        services.AddScoped<HttpCurrentUser>();
        services.AddScoped<ICurrentUser>(provider => provider.GetRequiredService<HttpCurrentUser>());
        services.AddApiProblemDetails();
        services.ConfigureHttpJsonOptions(options =>
        {
            var json = options.SerializerOptions;
            json.Converters.Add(new JsonStringEnumConverter(allowIntegerValues: false));
            // A request that leaves out a field, or sends null where the contract has none, is a
            // 400 before validation runs; validators then check the values.
            json.RespectRequiredConstructorParameters = true;
            json.RespectNullableAnnotations = true;
            // Numbers are JSON numbers only, so the OpenAPI schema says number, not number-or-string.
            json.NumberHandling = JsonNumberHandling.Strict;
        });
        services.AddValidatorsFromAssemblyContaining<AppDbContext>(includeInternalTypes: true);
        services.AddData(configuration);
        services.AddAuth(environment);
        services.AddRateLimits(configuration);
        services.AddImageStore(configuration);
        services.AddEmail();
        services.AddApiDocument();
        services.AddIdempotency();
        services.AddTelemetry(configuration, environment);
        return services;
    }
}
