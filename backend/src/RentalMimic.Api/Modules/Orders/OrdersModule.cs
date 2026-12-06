namespace RentalMimic.Api.Modules.Orders;

public static class OrdersModule
{
    public static IServiceCollection AddOrdersModule(this IServiceCollection services) => services;

    public static RouteGroupBuilder MapOrdersModule(this RouteGroupBuilder api) => api.MapOrders();
}
