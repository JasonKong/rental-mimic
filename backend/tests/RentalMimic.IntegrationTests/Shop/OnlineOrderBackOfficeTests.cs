using System.Net;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure.Http;
using RentalMimic.Api.Modules.Orders;
using RentalMimic.Api.Modules.Shop;
using RentalMimic.IntegrationTests.Infrastructure;
using RentalMimic.IntegrationTests.Orders;

namespace RentalMimic.IntegrationTests.Shop;

/// <summary>
/// The design's M13 online orders in the back office: staff see where an order was placed and
/// filter by it, see the customer's login in its history, see it marked on the board, and pick it
/// up and take it back with the actions they already use.
/// </summary>
public sealed class OnlineOrderBackOfficeTests(ApiFactory api) : OrderTestBase(api)
{
    private const string Buyer = "buyer@harbour.example";

    /// <summary>From Monday 22:00 to Tuesday 08:00, the pickup.</summary>
    private static readonly TimeSpan ToPickup = TimeSpan.FromHours(10);

    /// <summary>From Tuesday 08:00 to Thursday 17:00, the return.</summary>
    private static readonly TimeSpan ToReturn = TimeSpan.FromHours(57);

    [Fact]
    public async Task The_order_list_shows_where_each_order_was_placed_and_filters_by_it()
    {
        var online = await PlaceOnlineAsync();
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        var staffMade = await CreateOrderAsync(staff, NewOrder(lines: (Loader.Id, 1)));

        var all = await ListAsync(staff, "");
        var onlineOnly = await ListAsync(staff, "?source=Online");
        var staffOnly = await ListAsync(staff, "?source=BackOffice");

        Assert.Equal(
            [(staffMade.Id, OrderSource.BackOffice), (online.Id, OrderSource.Online)],
            all.Select(o => (o.Id, o.Source)));
        Assert.Equal([online.Id], onlineOnly.Select(o => o.Id));
        Assert.Equal([staffMade.Id], staffOnly.Select(o => o.Id));
        Assert.Equal(OrderSource.Online, (await GetOrderAsync(staff, online.Id)).Source);
        Assert.Equal(OrderSource.BackOffice, (await GetOrderAsync(staff, staffMade.Id)).Source);
    }

    [Fact]
    public async Task An_online_orders_history_names_the_customers_login_and_staff_by_their_own_names()
    {
        var online = await PlaceOnlineAsync();
        using var tuesday = await LaterAsync(ToPickup);
        await CheckedOutAsync(tuesday, await GetOrderAsync(tuesday, online.Id));

        var events = await GetAsync<List<OrderEventResponse>>(tuesday, $"/api/orders/{online.Id}/events");

        Assert.Equal(
            [
                (OrderEventType.Created, "buyer", true),
                (OrderEventType.Confirmed, "buyer", true),
                (OrderEventType.CheckedOut, "akl.staff", false),
            ],
            events.Select(e => (e.Type, e.ByName, e.ByCustomer)));
    }

    [Fact]
    public async Task The_board_marks_online_orders()
    {
        var online = await PlaceOnlineAsync();
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        var staffMade = await ConfirmedAsync(staff, await CreateOrderAsync(staff, NewOrder(lines: (Loader.Id, 1))));

        var board = await GetAsync<BranchBoard>(staff, $"/api/branches/{World.Auckland.Id}/board?date=2027-03-02");

        Assert.Equal(
            [(online.Id, OrderSource.Online), (staffMade.Id, OrderSource.BackOffice)],
            board.Pickups.OrderBy(o => o.Id).Select(o => (o.Id, o.Source)));
    }

    [Fact]
    public async Task Staff_pick_up_and_take_back_an_online_order_with_the_usual_actions()
    {
        var online = await PlaceOnlineAsync();
        using var tuesday = await LaterAsync(ToPickup);

        var onRent = await CheckedOutAsync(tuesday, await GetOrderAsync(tuesday, online.Id));
        using var thursday = await LaterAsync(ToReturn);
        var returned = await PaidInFullAsync(thursday, await CheckedInAsync(thursday, onRent));
        var closed = await (await SendAsync(thursday, HttpMethod.Post, $"/api/orders/{online.Id}/close", ifMatch: IfMatch(returned)))
            .ReadOkJsonAsync<OrderResponse>();

        Assert.Equal(
            [OrderStatus.OnRent, OrderStatus.Returned, OrderStatus.Closed],
            new[] { onRent.Status, returned.Status, closed.Status });
        Assert.Equal(OrderSource.Online, closed.Source);
    }

    /// <summary>The buyer, a login of the account customer, puts one mini in the cart and places it.</summary>
    private async Task<OrderResponse> PlaceOnlineAsync()
    {
        await Api.CreateCustomerLoginAsync(Buyer, Account.Id);
        using var client = await Api.SignedInShopClientAsync(Buyer);
        var cart = await (await SendAsync(
                client,
                HttpMethod.Post,
                "/api/shop/cart/lines",
                new { product = Mini.Slug, quantity = 1, branch = "auckland", pickupAt = Tomorrow8, returnAt = Thursday17 }))
            .ReadOkJsonAsync<CartResponse>();
        var placed = await (await SendAsync(
                client, HttpMethod.Post, "/api/shop/orders", new { expectedTotal = cart.Price!.Total.Amount }, $"\"{cart.Version}\""))
            .ReadOkJsonAsync<ShopOrderResponse>(HttpStatusCode.Created);
        var id = await Api.QueryAsync(db => db.Set<Order>().Where(o => o.Number == placed.Number).Select(o => o.Id).SingleAsync(Ct));
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        return await GetOrderAsync(staff, id);
    }

    private static async Task<List<OrderSummary>> ListAsync(HttpClient client, string query) =>
        (await GetAsync<PagedResult<OrderSummary>>(client, $"/api/orders{query}")).Items.ToList();
}
