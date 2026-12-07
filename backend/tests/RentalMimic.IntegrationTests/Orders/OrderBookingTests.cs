using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Modules.Orders;
using RentalMimic.IntegrationTests.Infrastructure;

namespace RentalMimic.IntegrationTests.Orders;

/// <summary>
/// The design's M13 order booking service as the staff endpoints use it: what staff create and
/// confirm is placed in the back office. The shop's use of it is tested with the shop's orders.
/// </summary>
public sealed class OrderBookingTests(ApiFactory api) : OrderTestBase(api)
{
    [Fact]
    public async Task An_order_staff_create_and_confirm_is_from_the_back_office()
    {
        using var client = await SignedInClientAsync(TestData.AucklandStaffEmail);

        var quote = await CreateOrderAsync(client, NewOrder());
        var quoteSource = await SourceAsync(quote.Id);
        await ConfirmedAsync(client, quote);

        Assert.Equal((OrderSource.BackOffice, OrderSource.BackOffice), (quoteSource, await SourceAsync(quote.Id)));
        Assert.Equal(
            [OrderEventType.Created, OrderEventType.Confirmed],
            (await EventsAsync(quote.Id)).Select(e => e.Type));
    }

    private Task<OrderSource> SourceAsync(int orderId) =>
        Api.QueryAsync(db => db.Set<Order>().Where(o => o.Id == orderId).Select(o => o.Source).SingleAsync(Ct));
}
