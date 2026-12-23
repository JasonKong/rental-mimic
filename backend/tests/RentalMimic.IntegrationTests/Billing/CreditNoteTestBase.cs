using System.Net;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Modules.Billing;
using RentalMimic.Api.Modules.Orders;
using RentalMimic.IntegrationTests.Infrastructure;

namespace RentalMimic.IntegrationTests.Billing;

/// <summary>A closed order with a charge of 115.00 on it: with no discount, 736.00 invoiced and paid.</summary>
public abstract class CreditNoteTestBase(ApiFactory api) : BillingTestBase(api)
{
    protected async Task<(HttpClient Manager, OrderResponse Order)> ClosedWithChargeAsync(decimal paid = 736m, int? customerId = null)
    {
        var (staff, order) = await ReturnedAsync(customerId: customerId);
        using var guard = staff;
        var charged = await OkAsync(await AddChargeAsync(staff, order, Charge(amount: 100m)));
        var version = charged.Version;
        if (paid > 0m)
        {
            version = (await OkAsync(await PayAsync(staff, order.Id, version, Money(paid)))).Version;
        }

        var manager = await SignedInClientAsync(TestData.NorthManagerEmail);
        var closed = await (await CloseAsync(manager, order.Id, version, (await SettlementOfAsync(manager, order.Id)).Balance.Amount == "0.00" ? null : WriteOff("Waived")))
            .ReadOkJsonAsync<OrderResponse>();
        return (manager, closed);
    }

    protected static object Hire(decimal amount) => new { kind = "Hire", index = 0, amount };

    protected static object OfCharge(decimal amount) => new { kind = "Charge", index = 0, amount };

    protected static Task<HttpResponseMessage> IssueAsync(HttpClient client, int orderId, string version, string reason, params object[] lines) =>
        SendAsync(client, HttpMethod.Post, $"/api/orders/{orderId}/credit-notes", new { reason, lines }, $"\"{version}\"");

    protected static async Task<SettlementResponse> IssueOkAsync(HttpClient client, int orderId, string version, string reason, params object[] lines) =>
        await OkAsync(await IssueAsync(client, orderId, version, reason, lines));

    protected static Task<CreditNotesResponse> NotesOfAsync(HttpClient client, int orderId) =>
        GetAsync<CreditNotesResponse>(client, $"/api/orders/{orderId}/credit-notes");

    protected Task<List<CreditNote>> NotesAsync() =>
        Api.QueryAsync(db => db.Set<CreditNote>().AsNoTracking().OrderBy(n => n.Id).ToListAsync(Ct));
}
