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
            options.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
        services.AddValidatorsFromAssemblyContaining<AppDbContext>(includeInternalTypes: true);
        services.AddData(configuration);
        services.AddAuth(environment);
        return services;
    }
}
