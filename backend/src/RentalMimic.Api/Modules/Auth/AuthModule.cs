namespace RentalMimic.Api.Modules.Auth;

public static class AuthModule
{
    public static IServiceCollection AddAuthModule(this IServiceCollection services) =>
        services.AddScoped<AuditLog>();
}
