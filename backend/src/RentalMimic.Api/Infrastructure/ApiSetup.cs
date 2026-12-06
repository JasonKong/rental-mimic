using System.Text.Json.Serialization;
using FluentValidation;
using RentalMimic.Api.Infrastructure.Data;
using RentalMimic.Api.Infrastructure.Errors;
using RentalMimic.Api.Infrastructure.Security;

namespace RentalMimic.Api.Infrastructure;

public static class ApiSetup
{
    public static IServiceCollection AddApiInfrastructure(
        this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        services.AddSingleton(TimeProvider.System);
        services.AddHttpContextAccessor();
        services.AddScoped<ICurrentUser, HttpCurrentUser>();
        services.AddApiProblemDetails();
        services.ConfigureHttpJsonOptions(options =>
        {
            var json = options.SerializerOptions;
            json.Converters.Add(new JsonStringEnumConverter(allowIntegerValues: false));
            // A request that leaves out a field, or sends null where the contract has none, is a
            // 400 before validation runs; validators then check the values.
            json.RespectRequiredConstructorParameters = true;
            json.RespectNullableAnnotations = true;
        });
        services.AddValidatorsFromAssemblyContaining<AppDbContext>(includeInternalTypes: true);
        services.AddData(configuration);
        services.AddAuth(environment);
        return services;
    }
}
