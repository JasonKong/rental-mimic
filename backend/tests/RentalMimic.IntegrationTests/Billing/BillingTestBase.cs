using System.Net;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Modules.Billing;
using RentalMimic.Api.Modules.Orders;
using RentalMimic.IntegrationTests.Infrastructure;
using RentalMimic.IntegrationTests.Orders;

namespace RentalMimic.IntegrationTests.Billing;

/// <summary>What the M16 settlement tests share: an order at Auckland brought to Returned, one of its two units damaged.</summary>
public abstract class BillingTestBase(ApiFactory api) : OrderTestBase(api)
{
    /// <summary>From the test clock's start, Monday 22:00 in Auckland, to Tuesday 08:00, the default pickup.</summary>
    protected static readonly TimeSpan ToPickup = TimeSpan.FromHours(10);

    /// <summary>From Tuesday 08:00 to Thursday 17:00, the default return.</summary>
    protected static readonly TimeSpan ToReturn = TimeSpan.FromHours(57);

    /// <summary>Order 621.00 NZD in all: three days at 180, less nothing, plus 15 % tax.</summary>
    protected const string OrderTotal = "621.00";

    /// <summary>Checks out a reserved order and takes it back on Thursday, EXC-0001 damaged when <paramref name="damaged"/>. The client it returns is signed in Thursday.</summary>
    protected async Task<(HttpClient Staff, OrderResponse Order)> ReturnedAsync(bool damaged = true, int quantity = 1)
    {
        using (var monday = await SignedInClientAsync(TestData.AucklandStaffEmail))
        {
            var created = await CreateOrderAsync(monday, NewOrder(lines: (Mini.Id, quantity)));
            _ = await ConfirmedAsync(monday, created);
            var tuesday = await LaterAsync(ToPickup);
            var reserved = await GetOrderAsync(tuesday, created.Id);
            var onRent = await CheckedOutAsync(tuesday, reserved);
            var thursday = await LaterAsync(ToReturn);
            var units = onRent.Lines.SelectMany(l => l.Assets).Select((a, i) => new
            {
                assetId = a.AssetId,
                condition = damaged && i == 0 ? ReturnCondition.Damaged : ReturnCondition.Good,
                note = damaged && i == 0 ? "Bent bucket teeth" : null,
            }).ToArray();
            var returned = await (await SendAsync(thursday, HttpMethod.Post, $"/api/orders/{onRent.Id}/check-in", new { units }, IfMatch(onRent)))
                .ReadOkJsonAsync<OrderResponse>();
            return (thursday, returned);
        }
    }

    protected static Task<HttpResponseMessage> AddChargeAsync(
        HttpClient client, OrderResponse order, object body, string? ifMatch = null, string? key = null) =>
        SendAsync(client, HttpMethod.Post, $"/api/orders/{order.Id}/charges", body, ifMatch ?? IfMatch(order), key);

    protected static object Charge(string type = "Cleaning", string description = "Mud on the tracks", decimal amount = 100m, int? assetId = null) =>
        new { type, description, amount, assetId };

    protected static async Task<SettlementResponse> SettlementOfAsync(HttpClient client, int orderId) =>
        await GetAsync<SettlementResponse>(client, $"/api/orders/{orderId}/settlement");

    protected static string IfMatch(SettlementResponse settlement) => $"\"{settlement.Version}\"";

    protected static async Task<SettlementResponse> OkAsync(HttpResponseMessage response) =>
        await response.ReadOkJsonAsync<SettlementResponse>(HttpStatusCode.OK);

    protected static Task<HttpResponseMessage> PayAsync(
        HttpClient client, int orderId, string version, object body, string? key = null) =>
        SendAsync(client, HttpMethod.Post, $"/api/orders/{orderId}/payments", body, $"\"{version}\"", key);

    protected static object Money(decimal amount, string kind = "Payment", string method = "Cash", string? reference = null) =>
        new { kind, method, amount, reference };

    protected Task<List<OrderPayment>> BranchPaymentsAsync() =>
        Api.QueryAsync(db => db.Set<OrderPayment>().AsNoTracking().OrderBy(p => p.Id).ToListAsync(Ct));

    protected Task<List<OrderCharge>> ChargesAsync() =>
        Api.QueryAsync(db => db.Set<OrderCharge>().AsNoTracking().OrderBy(c => c.Id).ToListAsync(Ct));
}
