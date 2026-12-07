using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Infrastructure.Email;
using RentalMimic.Api.Infrastructure.Idempotency;
using RentalMimic.Api.Modules.Availability;
using RentalMimic.Api.Modules.Orders;
using RentalMimic.Api.Modules.Shop;
using RentalMimic.IntegrationTests.Infrastructure;
using RentalMimic.IntegrationTests.Orders;
using static RentalMimic.IntegrationTests.Infrastructure.ProblemDetailsTests;

namespace RentalMimic.IntegrationTests.Shop;

/// <summary>
/// The design's M13 placing of an order: one transaction from the cart to a reserved online order,
/// the confirmation email and no cart; a changed price or a unit gone changes nothing; one key, one order.
/// </summary>
public sealed class ShopOrderTests(ApiFactory api) : OrderTestBase(api)
{
    private const string Buyer = "buyer@harbour.example";

    [Fact]
    public async Task Placing_the_cart_reserves_an_online_order_converts_the_holds_and_empties_the_cart()
    {
        using var client = await BuyerAsync();
        var cart = await AddAsync(client, Mini.Slug, 1);
        var held = Assert.Single(await BookingsAsync());
        var login = await Api.QueryAsync(db => db.Users.Where(u => u.Email == Buyer).Select(u => u.Id).SingleAsync(Ct));

        var response = await PlaceAsync(client, cart, cart.Price!.Total.Amount, key: "first");
        var order = await response.ReadOkJsonAsync<ShopOrderResponse>(HttpStatusCode.Created);

        Assert.Equal($"/api/shop/orders/{order.Number}", response.Headers.Location?.OriginalString);
        Assert.Equal($"\"{order.Version}\"", response.Headers.ETag?.Tag);
        Assert.StartsWith("AKL01-", order.Number, StringComparison.Ordinal);
        Assert.Equal((OrderStatus.Reserved, "auckland", cart.PickupAt, cart.ReturnAt), (order.Status, order.Branch.Slug, order.PickupAt, order.ReturnAt));
        Assert.Equal((cart.Price.Total, cart.Price.Tax, 12.5m), (order.Total, order.Tax, order.DiscountPercent));
        Assert.Equal((Mini.Slug, 1, Nzd("472.50")), (Assert.Single(order.Lines).Product, order.Lines[0].Quantity, order.Lines[0].Net));

        var saved = await Api.QueryAsync(db => db.Set<Order>().Include(o => o.Lines).ThenInclude(l => l.Assets).SingleAsync(Ct));
        Assert.Equal((OrderSource.Online, Account.Id, OrderStatus.Reserved), (saved.Source, saved.CustomerId, saved.Status));
        Assert.Equal(held.AssetId, Assert.Single(Assert.Single(saved.Lines).Assets).AssetId);
        var events = await EventsAsync(saved.Id);
        Assert.Equal([OrderEventType.Created, OrderEventType.Confirmed], events.Select(e => e.Type));
        Assert.All(events, e => Assert.Equal(login, e.By));
        var bookings = await BookingsAsync();
        Assert.Equal(
            [(BookingKind.Hold, BookingStatus.Released), (BookingKind.Order, BookingStatus.Active)],
            bookings.Select(b => (b.Kind, b.Status)));

        Assert.Null((await GetCartAsync(client)).Version);
        var email = Assert.Single(await Api.EmailsAsync(), m => m.Purpose == ShopEmails.Purposes.OrderConfirmed);
        Assert.Equal((Buyer, $"Your Mimic Hire booking {order.Number}"), (email.To, email.Subject));
        Assert.Contains($"Total to pay at the branch: {order.Total.Amount} NZD", email.TextBody, StringComparison.Ordinal);
        Assert.EndsWith($"/account/orders/{order.Number}", EmailTestData.LinkIn(email).AbsoluteUri, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Staff_see_the_online_order_and_who_placed_it()
    {
        using var client = await BuyerAsync();
        var cart = await AddAsync(client, Mini.Slug, 1);
        var order = await (await PlaceAsync(client, cart, cart.Price!.Total.Amount)).ReadOkJsonAsync<ShopOrderResponse>(HttpStatusCode.Created);
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        var id = await Api.QueryAsync(db => db.Set<Order>().Where(o => o.Number == order.Number).Select(o => o.Id).SingleAsync(Ct));

        var seen = await GetOrderAsync(staff, id);

        Assert.Equal((OrderStatus.Reserved, order.Number, Account.Id), (seen.Status, seen.Number, seen.Customer.Id));
        Assert.Equal(["EXC-0001"], Tags(seen));
    }

    [Fact]
    public async Task A_changed_price_answers_with_the_new_total_and_changes_nothing()
    {
        using var client = await BuyerAsync();
        var cart = await AddAsync(client, Mini.Slug, 1);

        var refused = await PlaceAsync(client, cart, "1.00");

        await AssertProblem(refused, HttpStatusCode.Conflict, "PRICE_CHANGED");
        using var problem = JsonDocument.Parse(await refused.Content.ReadAsStringAsync(Ct));
        Assert.Equal(cart.Price!.Total.Amount, problem.RootElement.GetProperty("total").GetProperty("amount").GetString());
        await AssertNothingChangedAsync(client, cart);
    }

    [Fact]
    public async Task A_unit_gone_since_the_hold_ran_out_is_not_available_and_changes_nothing()
    {
        using var client = await BuyerAsync();
        var cart = await AddAsync(client, Mini.Slug, 1);
        Api.Time.Advance(HoldRules.Lifetime + TimeSpan.FromMinutes(1));
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        await (await staff.SendJsonAsync(
                HttpMethod.Post,
                "/api/availability/holds",
                new { branchId = World.Auckland.Id, productId = Mini.Id, quantity = 2, startAt = Tomorrow8, endAt = Thursday17 }))
            .ReadOkJsonAsync<HoldResponse>(HttpStatusCode.Created);

        var refused = await PlaceAsync(client, cart, cart.Price!.Total.Amount);

        await AssertProblem(refused, HttpStatusCode.Conflict, "NOT_AVAILABLE");
        using var problem = JsonDocument.Parse(await refused.Content.ReadAsStringAsync(Ct));
        Assert.Equal(Mini.Slug, problem.RootElement.GetProperty("product").GetString());
        Assert.False(problem.RootElement.TryGetProperty("free", out _));
        Assert.Equal(0, await OrderCountAsync());
        Assert.Equal(cart.Version, (await GetCartAsync(client)).Version);
    }

    [Fact]
    public async Task Units_still_free_after_the_hold_ran_out_are_ordered()
    {
        using var client = await BuyerAsync();
        var cart = await AddAsync(client, Mini.Slug, 1);
        Api.Time.Advance(HoldRules.Lifetime + TimeSpan.FromMinutes(1));

        var placed = await PlaceAsync(client, cart, cart.Price!.Total.Amount);

        Assert.Equal(HttpStatusCode.Created, placed.StatusCode);
        Assert.Equal(1, await OrderCountAsync());
    }

    [Fact]
    public async Task The_same_key_makes_one_order_and_a_second_try_without_it_finds_the_cart_empty()
    {
        using var client = await BuyerAsync();
        var cart = await AddAsync(client, Mini.Slug, 1);

        var first = await (await PlaceAsync(client, cart, cart.Price!.Total.Amount, key: "once")).ReadOkJsonAsync<ShopOrderResponse>(HttpStatusCode.Created);
        var replay = await PlaceAsync(client, cart, cart.Price.Total.Amount, key: "once");
        var again = await PlaceAsync(client, cart, cart.Price.Total.Amount);

        Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
        Assert.Equal(first.Number, (await replay.ReadOkJsonAsync<ShopOrderResponse>(HttpStatusCode.Created)).Number);
        Assert.True(replay.Headers.Contains(IdempotencyKeys.ReplayedHeaderName));
        await AssertProblem(again, HttpStatusCode.Conflict, "CONFLICT");
        Assert.Equal(1, await OrderCountAsync());
    }

    [Fact]
    public async Task Placing_needs_the_carts_version()
    {
        using var client = await BuyerAsync();
        var cart = await AddAsync(client, Mini.Slug, 1);
        await AddAsync(client, Loader.Slug, 1);

        var missing = await SendAsync(client, HttpMethod.Post, "/api/shop/orders", new { expectedTotal = cart.Price!.Total.Amount });
        var stale = await PlaceAsync(client, cart, cart.Price.Total.Amount);

        await AssertProblem(missing, HttpStatusCode.PreconditionRequired, "VERSION_REQUIRED");
        await AssertProblem(stale, HttpStatusCode.PreconditionFailed, "STALE_VERSION");
        Assert.Equal(0, await OrderCountAsync());
    }

    [Fact]
    public async Task A_login_whose_email_is_not_confirmed_cannot_order()
    {
        await Api.CreateCustomerLoginAsync("new@harbour.example");
        using var client = await Api.SignedInShopClientAsync("new@harbour.example");

        var refused = await SendAsync(client, HttpMethod.Post, "/api/shop/orders", new { expectedTotal = "1.00" }, "\"AAAAAAAAAAE=\"");

        await AssertProblem(refused, HttpStatusCode.Forbidden, "FORBIDDEN");
    }

    private async Task AssertNothingChangedAsync(HttpClient client, CartResponse cart)
    {
        Assert.Equal(0, await OrderCountAsync());
        var after = await GetCartAsync(client);
        Assert.Equal(cart.Version, after.Version);
        Assert.True(Assert.Single(after.Lines).Held);
        Assert.Empty(await Api.QueryAsync(db => db.Set<EmailMessage>().Where(m => m.Purpose == ShopEmails.Purposes.OrderConfirmed).ToListAsync(Ct)));
    }

    private async Task<HttpClient> BuyerAsync()
    {
        await Api.CreateCustomerLoginAsync(Buyer, Account.Id);
        return await Api.SignedInShopClientAsync(Buyer);
    }

    private static async Task<CartResponse> AddAsync(HttpClient client, string product, int quantity) =>
        await (await SendAsync(
                client,
                HttpMethod.Post,
                "/api/shop/cart/lines",
                new { product, quantity, branch = "auckland", pickupAt = Tomorrow8, returnAt = Thursday17 }))
            .ReadOkJsonAsync<CartResponse>();

    private static Task<HttpResponseMessage> PlaceAsync(HttpClient client, CartResponse cart, string expectedTotal, string? key = null) =>
        SendAsync(client, HttpMethod.Post, "/api/shop/orders", new { expectedTotal }, $"\"{cart.Version}\"", key);

    private static async Task<CartResponse> GetCartAsync(HttpClient client) =>
        await (await client.GetAsync(new Uri("/api/shop/cart", UriKind.Relative), Ct)).ReadOkJsonAsync<CartResponse>();
}
