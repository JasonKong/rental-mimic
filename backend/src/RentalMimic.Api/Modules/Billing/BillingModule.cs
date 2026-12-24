using RentalMimic.Api.Modules.Orders;

namespace RentalMimic.Api.Modules.Billing;

/// <summary>
/// Settling an order (M16): charges beyond the hire, what is taken and given back at the branch,
/// and the invoice. It calls the Orders module and reads the Payments module's deposit; Orders
/// reaches it only through the port it defines for closing an order.
/// </summary>
public static class BillingModule
{
    public static IServiceCollection AddBillingModule(this IServiceCollection services) =>
        services.AddScoped<SettlementContext>().AddScoped<InvoiceIssuer>().AddScoped<CreditNoteIssuer>().AddScoped<DebitNoteIssuer>().AddScoped<IOrderSettlement, OrderSettlement>();

    public static RouteGroupBuilder MapBillingModule(this RouteGroupBuilder api) => api.MapSettlement().MapCreditNotes().MapDebitNotes();
}
