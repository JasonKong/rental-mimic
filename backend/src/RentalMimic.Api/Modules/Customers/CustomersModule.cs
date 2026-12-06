namespace RentalMimic.Api.Modules.Customers;

public static class CustomersModule
{
    public static IServiceCollection AddCustomersModule(this IServiceCollection services) => services;

    public static RouteGroupBuilder MapCustomersModule(this RouteGroupBuilder api) => api.MapCustomers();
}
