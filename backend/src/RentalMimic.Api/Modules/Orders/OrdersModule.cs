namespace RentalMimic.Api.Modules.Orders;

public static class OrdersModule
{
    public static IServiceCollection AddOrdersModule(this IServiceCollection services) =>
        services
            .AddScoped<OrderActionContext>()
            .AddScoped<IOrderBooking, OrderBooking>()
            .AddSingleton<ReminderJob>()
            .AddHostedService<ReminderJobService>();

    public static RouteGroupBuilder MapOrdersModule(this RouteGroupBuilder api) => api.MapOrders().MapOrderReminders().MapOrderRepairs().MapOrderActions().MapOrderHandovers().MapBoard();
}
