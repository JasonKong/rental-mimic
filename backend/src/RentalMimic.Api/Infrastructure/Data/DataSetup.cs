using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace RentalMimic.Api.Infrastructure.Data;

public static class DataSetup
{
    public const string ConnectionStringName = "RentalMimic";

    public static IServiceCollection AddData(this IServiceCollection services, IConfiguration configuration)
    {
        // Interceptors are scoped, one per context; modules add their own as IInterceptor.
        services.AddScoped<AuditInterceptor>();
        services.AddScoped<IInterceptor>(provider => provider.GetRequiredService<AuditInterceptor>());
        services.AddDbContext<AppDbContext>((provider, options) =>
        {
            var connectionString = configuration.GetConnectionString(ConnectionStringName)
                ?? throw new InvalidOperationException($"ConnectionStrings:{ConnectionStringName} is not set.");
            options
                .UseSqlServer(connectionString, sql => sql.EnableRetryOnFailure())
                .AddInterceptors(provider.GetServices<IInterceptor>());
        });
        return services;
    }

    /// <summary>
    /// Applies pending migrations when <c>Database:MigrateOnStartup</c> is true (Development and tests).
    /// Other environments apply reviewed scripts instead.
    /// </summary>
    public static async Task MigrateDatabaseIfConfiguredAsync(this WebApplication app)
    {
        if (!app.Configuration.GetValue<bool>("Database:MigrateOnStartup"))
        {
            return;
        }

        await using var scope = app.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.MigrateAsync();
    }
}
