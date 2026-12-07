namespace RentalMimic.Api.Modules.Transfers;

public static class TransfersModule
{
    public static IServiceCollection AddTransfersModule(this IServiceCollection services) =>
        services.AddScoped<TransferActionContext>();

    public static RouteGroupBuilder MapTransfersModule(this RouteGroupBuilder api) => api.MapTransfers().MapTransferActions();
}
