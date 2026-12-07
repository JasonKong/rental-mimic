using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RentalMimic.Api.Modules.Availability;
using RentalMimic.Api.Modules.Orders;
using RentalMimic.Api.Modules.Shop;
using RentalMimic.IntegrationTests.Infrastructure;
using RentalMimic.IntegrationTests.Orders;
using static RentalMimic.IntegrationTests.Infrastructure.ProblemDetailsTests;

namespace RentalMimic.IntegrationTests.Shop;

/// <summary>
/// The design's M13 orders of a customer: theirs only, without quotes, newest pickup first; and
/// cancelling a reserved online order until 24 hours before its pickup.
/// </summary>
public sealed class ShopMyOrderTests(ApiFactory api) : OrderTestBase(api)
{
    private const string Buyer = "buyer@harbour.example";
    private const string Thursday8 = "2027-03-04T08:00";
    private const string Friday17 = "2027-03-05T17:00";

    [Fact]
    public async Task The_list_has_the_customers_orders_newest_pickup_first_without_quotes()
    {
        using var client = await BuyerAsync();
        var online = await PlaceAsync(client, Mini.Slug, Thursday8, Friday17);
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        var staffMade = await ConfirmedAsync(staff, await CreateOrderAsync(staff, NewOrder(customerId: Account.Id, lines: (Loader.Id, 1))));
        await CreateOrderAsync(staff, NewOrder(customerId: Account.Id));
        using var other = await BuyerAsync("other@builders.example", (await Api.CreateAccountAsync("Other Builders", "other@builders.example")).Id);
        await PlaceAsync(other, Mini.Slug, Thursday8, Friday17);

        var list = await GetAsync<List<ShopOrderSummary>>(client, "/api/shop/orders");

        Assert.Equal(
            [(online.Number, OrderStatus.Reserved, 1), (staffMade.Number, OrderStatus.Reserved, 1)],
            list.Select(o => (o.Number, o.Status, o.Units)));
        Assert.Equal((new ShopBranchRef("auckland", "Auckland"), online.Total), (list[0].Branch, list[0].Total));
    }

    [Fact]
    public async Task An_order_says_whether_and_until_when_it_can_be_cancelled_online()
    {
        using var client = await BuyerAsync();
        var later = await PlaceAsync(client, Mini.Slug, Thursday8, Friday17);
        var tomorrow = await PlaceAsync(client, Loader.Slug, Tomorrow8, Thursday17);
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        var staffMade = await ConfirmedAsync(staff, await CreateOrderAsync(staff, NewOrder(customerId: Account.Id, pickupAt: Thursday8, returnAt: Friday17)));

        var mine = await GetAsync<ShopOrderResponse>(client, $"/api/shop/orders/{later.Number}");
        var tooLate = await GetAsync<ShopOrderResponse>(client, $"/api/shop/orders/{tomorrow.Number}");
        var theirs = await GetAsync<ShopOrderResponse>(client, $"/api/shop/orders/{staffMade.Number}");

        Assert.Equal((true, new DateTimeOffset(2027, 3, 3, 8, 0, 0, TimeSpan.FromHours(13)), null), (mine.CanCancel, mine.CancelUntil, mine.CancelReason));
        Assert.Equal((false, new DateTimeOffset(2027, 3, 1, 8, 0, 0, TimeSpan.FromHours(13))), (tooLate.CanCancel, tooLate.CancelUntil));
        Assert.Contains("less than 24 hours", tooLate.CancelReason, StringComparison.Ordinal);
        Assert.Equal((false, null), (theirs.CanCancel, theirs.CancelUntil));
        Assert.Contains(OnlineCancelRule.CallTheBranch, theirs.CancelReason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Another_customers_order_a_quote_or_an_unknown_number_is_not_found()
    {
        using var other = await BuyerAsync("other@builders.example", (await Api.CreateAccountAsync("Other Builders", "other@builders.example")).Id);
        var theirs = await PlaceAsync(other, Mini.Slug, Thursday8, Friday17);
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        var quote = await CreateOrderAsync(staff, NewOrder(customerId: Account.Id));
        using var client = await BuyerAsync();

        foreach (var number in new[] { theirs.Number, quote.Number, "AKL01-999999" })
        {
            await AssertProblem(await client.GetAsync(new Uri($"/api/shop/orders/{number}", UriKind.Relative), Ct), HttpStatusCode.NotFound, "NOT_FOUND");
            await AssertProblem(
                await SendAsync(client, HttpMethod.Post, $"/api/shop/orders/{number}/cancel", ifMatch: "\"AAAAAAAAAAE=\""),
                HttpStatusCode.NotFound,
                "NOT_FOUND");
        }
    }

    [Fact]
    public async Task Cancelling_inside_the_rule_releases_the_units_writes_the_event_and_emails_the_customer()
    {
        using var client = await BuyerAsync();
        var order = await PlaceAsync(client, Mini.Slug, Thursday8, Friday17);
        var login = await Api.QueryAsync(db => db.Users.Where(u => u.Email == Buyer).Select(u => u.Id).SingleAsync(Ct));

        var response = await SendAsync(client, HttpMethod.Post, $"/api/shop/orders/{order.Number}/cancel", ifMatch: $"\"{order.Version}\"");
        var cancelled = await response.ReadOkJsonAsync<ShopOrderResponse>();

        Assert.Equal((OrderStatus.Cancelled, false), (cancelled.Status, cancelled.CanCancel));
        Assert.Equal($"\"{cancelled.Version}\"", response.Headers.ETag?.Tag);
        Assert.DoesNotContain(await BookingsAsync(), b => b.Kind == BookingKind.Order && b.Status == BookingStatus.Active);
        var id = await Api.QueryAsync(db => db.Set<Order>().Where(o => o.Number == order.Number).Select(o => o.Id).SingleAsync(Ct));
        var last = (await EventsAsync(id))[^1];
        Assert.Equal((OrderEventType.Cancelled, login), (last.Type, last.By));
        Assert.Contains("Cancelled online.", last.Data, StringComparison.Ordinal);
        var email = Assert.Single(await Api.EmailsAsync(), m => m.Purpose == ShopEmails.Purposes.OrderCancelled);
        Assert.Equal((Buyer, $"Your Mimic Hire booking {order.Number} is cancelled"), (email.To, email.Subject));
    }

    [Fact]
    public async Task Too_late_or_made_with_staff_is_refused_saying_to_call_the_branch()
    {
        using var client = await BuyerAsync();
        var tomorrow = await PlaceAsync(client, Mini.Slug, Tomorrow8, Thursday17);
        using var staff = await SignedInClientAsync(TestData.AucklandStaffEmail);
        var staffMade = await ConfirmedAsync(staff, await CreateOrderAsync(staff, NewOrder(customerId: Account.Id, pickupAt: Thursday8, returnAt: Friday17, lines: (Loader.Id, 1))));

        foreach (var (number, version) in new[] { (tomorrow.Number, tomorrow.Version), (staffMade.Number, staffMade.Version) })
        {
            var refused = await SendAsync(client, HttpMethod.Post, $"/api/shop/orders/{number}/cancel", ifMatch: $"\"{version}\"");

            await AssertProblem(refused, HttpStatusCode.Conflict, "INVALID_TRANSITION");
            using var problem = JsonDocument.Parse(await refused.Content.ReadAsStringAsync(Ct));
            Assert.Contains(OnlineCancelRule.CallTheBranch, problem.RootElement.GetProperty("detail").GetString(), StringComparison.Ordinal);
        }

        Assert.Equal(2, await Api.QueryAsync(db => db.Set<Order>().CountAsync(o => o.Status == OrderStatus.Reserved, Ct)));
    }

    [Fact]
    public async Task Cancelling_needs_the_orders_version_and_happens_once()
    {
        using var client = await BuyerAsync();
        var order = await PlaceAsync(client, Mini.Slug, Thursday8, Friday17);
        var url = $"/api/shop/orders/{order.Number}/cancel";

        var missing = await SendAsync(client, HttpMethod.Post, url);
        var stale = await SendAsync(client, HttpMethod.Post, url, ifMatch: "\"AAAAAAAAAAE=\"");
        var cancelled = await (await SendAsync(client, HttpMethod.Post, url, ifMatch: $"\"{order.Version}\"")).ReadOkJsonAsync<ShopOrderResponse>();
        var again = await SendAsync(client, HttpMethod.Post, url, ifMatch: $"\"{cancelled.Version}\"");

        await AssertProblem(missing, HttpStatusCode.PreconditionRequired, "VERSION_REQUIRED");
        await AssertProblem(stale, HttpStatusCode.PreconditionFailed, "STALE_VERSION");
        await AssertProblem(again, HttpStatusCode.Conflict, "INVALID_TRANSITION");
    }

    [Fact]
    public async Task Every_order_answer_says_not_to_cache_it()
    {
        using var client = await BuyerAsync();
        var cart = await (await SendAsync(
                client,
                HttpMethod.Post,
                "/api/shop/cart/lines",
                new { product = Mini.Slug, quantity = 1, branch = "auckland", pickupAt = Thursday8, returnAt = Friday17 }))
            .ReadOkJsonAsync<CartResponse>();

        var placed = await SendAsync(
            client, HttpMethod.Post, "/api/shop/orders", new { expectedTotal = cart.Price!.Total.Amount }, $"\"{cart.Version}\"");
        var order = await placed.ReadOkJsonAsync<ShopOrderResponse>(HttpStatusCode.Created);
        var list = await client.GetAsync(new Uri("/api/shop/orders", UriKind.Relative), Ct);
        var one = await client.GetAsync(new Uri($"/api/shop/orders/{order.Number}", UriKind.Relative), Ct);
        var cancelled = await SendAsync(client, HttpMethod.Post, $"/api/shop/orders/{order.Number}/cancel", ifMatch: $"\"{order.Version}\"");

        Assert.All([list, one, cancelled], response => Assert.Equal(HttpStatusCode.OK, response.StatusCode));
        Assert.All([placed, list, one, cancelled], response => Assert.True(response.Headers.CacheControl?.NoStore));
    }

    private async Task<HttpClient> BuyerAsync(string email = Buyer, int? customerId = null)
    {
        await Api.CreateCustomerLoginAsync(email, customerId ?? Account.Id);
        return await Api.SignedInShopClientAsync(email);
    }

    /// <summary>Adds one unit to an empty cart for the period and places it.</summary>
    private static async Task<ShopOrderResponse> PlaceAsync(HttpClient client, string product, string pickupAt, string returnAt)
    {
        var cart = await (await SendAsync(
                client, HttpMethod.Post, "/api/shop/cart/lines", new { product, quantity = 1, branch = "auckland", pickupAt, returnAt }))
            .ReadOkJsonAsync<CartResponse>();
        return await (await SendAsync(
                client, HttpMethod.Post, "/api/shop/orders", new { expectedTotal = cart.Price!.Total.Amount }, $"\"{cart.Version}\""))
            .ReadOkJsonAsync<ShopOrderResponse>(HttpStatusCode.Created);
    }
}
